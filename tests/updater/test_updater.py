"""Tests für den Update-Ablauf des Updaters (Sicherung, Rollback) ohne Docker: Befehle werden nur aufgezeichnet.

Aufruf: python3 -m unittest discover -s tests/updater
"""
import importlib.util
import os
import unittest
import unittest.mock

HERE = os.path.dirname(os.path.abspath(__file__))
SPEC = importlib.util.spec_from_file_location("updater", os.path.join(HERE, "..", "..", "updater", "updater.py"))


def load():
    module = importlib.util.module_from_spec(SPEC)
    SPEC.loader.exec_module(module)
    return module


class UpdateFlowTests(unittest.TestCase):
    def setUp(self):
        self.u = load()
        self.u.HEALTH_TIMEOUT = 1
        self.commands = []
        self.u.compose_project = lambda: "ylm"
        self.u.current_server_version = lambda project: "0.14.3"
        self.u.follow_up_refresh = lambda trigger: None
        self.u.verify_image = lambda base, env: True

        def run(cmd, env):
            self.commands.append((cmd, env.get("YLM_VERSION")))

        def run_capture(cmd, env):
            self.commands.append((cmd, env.get("YLM_VERSION")))
            return "2026-12-05 10:00:00 Sicherung erstellt: ylm-20261205-100000.tar.gz.enc (12K)\n"

        self.u.run = run
        self.u.run_capture = run_capture
        self.u.lock.acquire()

    def tail(self, cmd):
        return cmd[cmd.index("ylm") + 3:]

    def test_success_backs_up_first_and_keeps_new_version(self):
        self.u.wait_healthy = lambda timeout: True
        self.u.do_update("0.14.4")
        self.assertEqual("done", self.u.state["state"])
        self.assertEqual("ylm-20261205-100000.tar.gz.enc", self.u.state["backup"])
        steps = [self.tail(c) for c, _ in self.commands]
        self.assertEqual(["exec", "-T", "backup", "sh", "/backup.sh", "now"], steps[0])
        self.assertEqual(["pull", "server"], steps[1])
        self.assertFalse(any("restore" in s for s in steps))

    def test_unhealthy_server_rolls_back_data_and_version(self):
        results = iter([False, True])  # neue Version wird nicht bereit, vorige schon
        self.u.wait_healthy = lambda timeout: next(results)
        self.u.do_update("0.14.4")
        self.assertEqual("failed", self.u.state["state"])
        self.assertTrue(self.u.state["rolledBack"])
        steps = [(self.tail(c), v) for c, v in self.commands]
        self.assertIn((["stop", "server"], "0.14.3"), steps)
        self.assertIn((["exec", "-T", "backup", "sh", "/backup.sh", "restore", "ylm-20261205-100000.tar.gz.enc"], "0.14.3"), steps)
        self.assertEqual((["up", "-d", "--no-build", "--no-deps", "server"], "0.14.3"), steps[-1])

    def test_failed_backup_aborts_before_pull(self):
        def broken(cmd, env):
            raise RuntimeError("Befehl fehlgeschlagen (1)")

        self.u.run_capture = broken
        self.u.do_update("0.14.4")
        self.assertEqual("failed", self.u.state["state"])
        self.assertEqual([], self.commands)
        self.assertIn("YLM_UPDATE_BACKUP=off", self.u.state["log"][-1])

    def test_wait_healthy_polls_until_ok(self):
        answers = iter([None, {"status": "degraded"}, {"status": "ok"}])
        self.u.server_info = lambda: next(answers)
        with unittest.mock.patch.object(self.u.time, "sleep"):
            self.assertTrue(self.u.wait_healthy(60))

    def test_unverified_image_is_refused_with_require(self):
        self.u.VERIFY = "require"
        self.u.verify_image = lambda base, env: False
        self.u.wait_healthy = lambda timeout: True
        self.u.do_update("0.14.4")
        self.assertEqual("failed", self.u.state["state"])
        self.assertFalse(any(self.tail(c)[:1] == ["up"] for c, _ in self.commands))

    def test_unverified_image_only_warns_by_default(self):
        self.u.verify_image = lambda base, env: False
        self.u.wait_healthy = lambda timeout: True
        self.u.do_update("0.14.4")
        self.assertEqual("done", self.u.state["state"])
        self.assertFalse(self.u.state["verified"])
        self.assertTrue(any("UPDATE_VERIFY=warn" in line for line in self.u.state["log"]))

    def test_backup_can_be_switched_off(self):
        self.u.UPDATE_BACKUP = False
        self.u.wait_healthy = lambda timeout: True
        self.u.do_update(None)
        self.assertEqual("done", self.u.state["state"])
        self.assertEqual(["pull", "server"], self.tail(self.commands[0][0]))


if __name__ == "__main__":
    unittest.main()
