# Operations (summary)

**English** · [Deutsch, complete](../BETRIEB.md)

This page covers what you need to run Yubikey Lifecycle Manager: install variants, network, backups, updates, settings and uninstalling. The German [BETRIEB.md](../BETRIEB.md) has every detail (reverse proxy examples, ZTNA, certificate renewal, users and roles, agent, API, notifications).

## Components

The platform is a small Docker Compose stack of released images; nothing is built on your machine.

| Service | Purpose |
|---|---|
| `server` | Web UI, API, agent connection |
| `db` | PostgreSQL |
| `backup` | daily encrypted backup to `backups/` |
| `backup-offsite` | optional copy of the backups to an external target (rclone) |
| `updater` | one-click updates; the only container with access to the Docker socket |
| `caddy` | HTTPS (internal CA, your own certificate or Let's Encrypt); not used behind a reverse proxy |

1 vCPU, 1 GB RAM and 10 GB disk are enough to start. Images: `ghcr.io/panpakapancake/yubikey-lifecycle-manager` (plus `-updater`, `-caddy`), for `linux/amd64` and `linux/arm64`.

## Choosing a variant

The platform manages sign-in methods in all connected tenants. **Do not expose it openly to the internet**; run it in the internal network or behind protected access (ZTNA, VPN, application proxy).

| Variant | Address | HTTPS |
|---|---|---|
| Internal with own CA (`--mode internal`, default) | `https://ylm.company.local` | Caddy with an internal CA; distribute the root certificate (`ylm-root-ca.crt`) via GPO/Intune |
| Internal with your certificate (`--mode cert --cert ylm.crt --key ylm.key`) | `https://ylm.company.com` | certificate from your PKI |
| Reverse proxy / ZTNA connector (`--mode proxy --url https://…`) | address of the proxy | done by the proxy; forward to port 8080 with `X-Forwarded-Proto`/`-Host` and WebSockets (`/hubs/`) |
| Public with Let's Encrypt (`--mode https`) | `https://ylm.example.com` | only if internet exposure is intended |
| Local on the admin PC (`install.ps1`) | `https://localhost` | internal CA, the script trusts it in Windows |

Network: outbound HTTPS to `login.microsoftonline.com`, `graph.microsoft.com` and, for updates, `ghcr.io`/`api.github.com` (signature checks additionally use `*.sigstore.dev`). Inbound only from the admin PCs. Entra never calls the platform; the sign-in redirect goes through the admin's browser, so an internal DNS name is enough. Agents connect outbound from the admin PC.

Install on Linux:

```bash
curl -fsSL https://raw.githubusercontent.com/PanPakaPancake/Yubikey-Lifecycle-Manager/main/install.sh | sudo bash
# unattended: … | sudo bash -s -- --mode internal --domain ylm.company.local --yes
```

Run the script again with another `--mode` to switch variants; data and `.env` are kept. Settings belong in `.env`, your own additions in `docker-compose.override.yml`. Do not edit `docker-compose.yml` or `deploy/`; the install script replaces them.

## First setup

Open `https://<address>/setup`, enter the setup token (`docker compose logs server | grep Setup-Token`), enter organization and address, then **Sign in with Microsoft** as Global Administrator of your home tenant (or Application Administrator plus Privileged Role Administrator). The platform creates its own app registration, certificate and admin consent. Which permissions it requests and why: [Permissions and privacy](PERMISSIONS-PRIVACY.md).

## Backups

The `backup` service backs up database and the `data` volume (app certificate, data-protection keys) daily at 02:30 into one archive in `backups/`, encrypted with `BACKUP_PASSPHRASE` (AES-256), and deletes archives older than 14 days. **Keep the passphrase in a password manager**; without it no backup can be restored.

```bash
docker compose exec backup sh /backup.sh now      # back up now
docker compose exec backup sh /backup.sh list     # list backups
docker compose stop server                        # restore:
docker compose exec backup sh /backup.sh restore ylm-20261119-023000.tar.gz.enc
docker compose start server
```

**Off-site copy:** set `BACKUP_REMOTE` (rclone syntax `NAME:PATH`) after configuring the target once with `docker compose run --rm backup-offsite config` (S3, Azure Blob, SMB, SFTP, WebDAV …). New backups are copied every 60 minutes; nothing is overwritten or deleted at the target unless `BACKUP_REMOTE_KEEP_DAYS` is set. Prefer retention rules or object lock at the target.

## Updates

- **One click:** **Global settings → Version and updates**. The updater backs up first, pulls the new image, checks its cosign signature, restarts the server and waits for `/healthz`. If the new version does not come up, it restores the backup and starts the previous version again. Then it updates the other containers.
- **Signatures:** images are signed with cosign (keyless via GitHub OIDC) and carry an SBOM and provenance. `YLM_UPDATE_VERIFY=warn` (default) logs the result, `require` refuses unsigned images, `off` skips the check. Check by hand:
  ```bash
  cosign verify ghcr.io/panpakapancake/yubikey-lifecycle-manager:0.14.4 \
    --certificate-oidc-issuer https://token.actions.githubusercontent.com \
    --certificate-identity-regexp '^https://github.com/PanPakaPancake/Yubikey-Lifecycle-Manager/\.github/workflows/(release|rebuild)\.yml@'
  ```
- **Security updates:** every day at `YLM_AUTO_REFRESH` (04:00) the updater reloads all images of the installed version (patched base images) and recreates changed containers. Keep the host (kernel, Docker) updated separately.
- **Install files:** run the install script again now and then; it also refreshes `docker-compose.yml` and `deploy/`.
- **Agents** update themselves from the server within 4 hours (can be turned off per PC or globally).
- Never use `docker compose up --build` on an installation.

## Monitoring

`/healthz` (no sign-in) returns `200` with version and database state, `503` without database. `/metrics` returns Prometheus metrics (agents connected, tenants, sync failures and age, keys by status, webhook backlog) once `YLM_METRICS_TOKEN` is set; call it with `Authorization: Bearer <token>`.

## Settings (`.env`)

| Variable | Default | Meaning |
|---|---|---|
| `POSTGRES_PASSWORD` | – | database password (required, do not change after install) |
| `YLM_PUBLIC_URL` | from setup | address for browsers, Entra and agents |
| `COMPOSE_PROFILES` | empty | `https` turns Caddy on |
| `YLM_DOMAIN`, `YLM_CADDY_TLS` | – | DNS name and TLS mode for Caddy |
| `YLM_BIND` | `127.0.0.1:8080` | address of the server port |
| `YLM_TRUSTED_PROXIES` | private networks | proxies whose forwarded headers are trusted |
| `UPDATER_TOKEN` | generated | secret for one-click updates; empty = off |
| `YLM_AUTO_REFRESH` | `04:00` | daily container security updates (`off`) |
| `YLM_UPDATE_BACKUP`, `YLM_UPDATE_VERIFY` | `on`, `warn` | backup/rollback and signature check on updates |
| `BACKUP_TIME`, `BACKUP_KEEP_DAYS`, `BACKUP_DIR` | `02:30`, `14`, `./backups` | backups (`BACKUP_TIME=off`) |
| `BACKUP_PASSPHRASE` | generated | encrypts the backups |
| `YLM_DATA_PROTECTION_KEY` | generated | encrypts the data-protection keys in the `data` volume (and with them app certificate, SMTP password, webhook secrets); included in encrypted backups. Existing installations get it when the install script runs again. Never change it while the platform runs |
| `YLM_GRAPH_PERMISSIONS` | `full` | `passkeys` = narrower Graph permissions (`UserAuthMethod-Passkey.ReadWrite.All` + `UserAuthenticationMethod.Read.All`); TAP and removing other methods are off. After switching, adjust the app registration's API permissions and grant admin consent again in every tenant |
| `BACKUP_REMOTE`, `BACKUP_REMOTE_KEEP_DAYS` | empty, `0` | off-site copy |
| `YLM_METRICS_TOKEN` | empty | enables `/metrics` |
| `YLM_CERT_AUTO_RENEW` | `true` | renew the app certificate 30 days before expiry |
| `YLM_REQUIRE_PHISHING_RESISTANT` | `false` | additionally check the admins' sign-in method (normally Conditional Access does that) |
| `TZ` | `Europe/Berlin` | time zone |

Further server options (`Ylm__…` in `docker-compose.override.yml`), e.g. `Ylm__OffboardingRetentionDays` (30), `Ylm__RecentSignInMinutes` (15, re-confirmation before critical actions), `Ylm__AgentInactiveDays` (90), `Ylm__AuditAnchorHours` (24), `Ylm__UpdateCheckEnabled` (true): see [BETRIEB.md, 1.8](../BETRIEB.md#18-einstellungen-umgebungsvariablen).

## Moving to another server

Back up on the old installation, install the new one with the script, copy the archive to `backups/`, restore. Then add the new redirect URIs `https://<new>/signin-oidc` and `https://<new>/api/tenants/consent-callback` to the platform's app registration in Entra. Local users need a new setup link (passkeys belong to the address), agents a new pairing code.

## Uninstalling

```bash
cd /opt/ylm                                   # Windows: cd $HOME\YubikeyLifecycleManager
docker compose exec backup sh /backup.sh now  # optional last backup, copy it away
docker compose --profile https down -v --remove-orphans
sudo rm -rf /opt/ylm
```

`down -v` deletes database, app certificate and keys **irreversibly**. Afterwards uninstall the agent on the PCs, remove the root certificate "Caddy Local Authority" (Windows local install), and delete the app registration "Yubikey Lifecycle Manager …" in your home tenant. In connected customer tenants the enterprise application stays until an admin deletes it there.
