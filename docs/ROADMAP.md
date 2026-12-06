# Roadmap

Stand: Dezember 2026. Die Liste zeigt, woran als Nächstes gearbeitet wird. Sie ist keine Zusage mit Termin;
Reihenfolge und Umfang können sich ändern. Vorschläge gern als [Issue](https://github.com/PanPakaPancake/Yubikey-Lifecycle-Manager/issues)
oder in den [Discussions](https://github.com/PanPakaPancake/Yubikey-Lifecycle-Manager/discussions).

*English summary: planned work for the next releases. Not a promise with dates. Ideas are welcome as issues or discussions, in English or German.*

## Bereits erledigt

Was schon fertig ist, steht im [Versionsverlauf](../web/src/changelog.md). Die ursprüngliche Planung vom November 2026
liegt im [Archiv](archiv/PLANUNG.md).

## Als Nächstes

| Thema | Worum es geht |
|---|---|
| Feinere Graph-Berechtigungen | Seit 0.14.4 wahlweise nur `UserAuthMethod-Passkey.ReadWrite.All` (`YLM_GRAPH_PERMISSIONS=passkeys`, ohne TAP und Methoden-Entfernen). Offen: Rollout-Funktionen so umbauen, dass sie ohne das volle Recht auskommen, und den Modus dann zum Standard machen. |
| Graph v1.0 statt beta | Die Registrierung im Auftrag nutzt `fido2Methods/creationOptions`. Seit Microsoft dies in v1.0 anbietet, wird v1.0 bevorzugt und beta nur noch als Rückfallebene genutzt; beta soll ganz entfallen. |
| Signiertes Agent-MSI | Signierung über die SignPath Foundation, siehe [SIGNIERUNG.md](SIGNIERUNG.md). Wartet auf die Freischaltung des Projekts. |

## Später

- react-router 8 und TypeScript 7, sobald die Werkzeuge (u. a. typescript-eslint) sie unterstützen.
- Weitere Identitätsanbieter neben Entra ID (noch keine konkrete Planung).

## Noch nicht mit echter Hardware geprüft

Diese Teile sind durch automatische Tests mit simuliertem Key und simuliertem Graph abgedeckt, wurden aber noch nicht
vollständig mit echten Geräten oder einem echten Tenant geprüft. Rückmeldungen dazu sind besonders willkommen:

- UAC-Abfrage beim Koppeln, Entkoppeln und Auto-Update des Agents auf Windows
- Tray-App in anderen Windows-Sprachen
- Automatische Erneuerung des App-Zertifikats (`addKey`) gegen einen echten Tenant
- Rücksprung (Rollback) des Updaters bei einer fehlerhaften Version
- Prüfung der Container-Signaturen mit cosign im Updater

## Mitmachen

Einstiegsaufgaben sind mit [`good first issue`](https://github.com/PanPakaPancake/Yubikey-Lifecycle-Manager/labels/good%20first%20issue)
markiert. Wie man die Entwicklungsumgebung aufsetzt, steht in [CONTRIBUTING.md](../CONTRIBUTING.md).
