# Betrieb und Installation

> Zum ersten Ausprobieren auf einem Windows-PC reicht die [bebilderte Installationsanleitung](INSTALLATION.md). Dieses Dokument beschreibt alle Varianten und den Betrieb im Detail.

## 1. Server installieren

Die Plattform läuft als kleiner Docker-Compose-Stapel aus fertigen Images. Gebaut wird nichts, es braucht nur Docker.

| Dienst | Aufgabe |
|---|---|
| `server` | Plattform (Web-Oberfläche, API, Agent-Verbindung) |
| `db` | PostgreSQL |
| `backup` | tägliche Datensicherung nach `backups/` (nutzt das PostgreSQL-Image, kein zusätzlicher Download) |
| `updater` | Update per Klick aus der Oberfläche |
| `caddy` | HTTPS mit interner CA, eigenem Zertifikat oder Let's Encrypt (nicht bei Reverse Proxy / ZTNA und `local`) |

Ressourcen: 1 vCPU, 1 GB RAM und 10 GB Platte reichen für den Anfang. Die Images liegen öffentlich auf GitHub (`ghcr.io/panpakapancake/yubikey-lifecycle-manager`, `…-updater`, `…-caddy`), jeweils für `linux/amd64` und `linux/arm64`.

### Welche Variante?

Die Plattform verwaltet Anmeldemethoden in allen angebundenen Tenants. Sie gehört deshalb **nicht offen ins Internet**, sondern ins interne Netz oder hinter einen geschützten Zugang (ZTNA, VPN, Application Proxy). Darauf sind die Varianten 1 bis 3 ausgelegt.

| Nr. | Variante | Adresse | HTTPS | Für wen |
|---|---|---|---|---|
| 1 | **Intern, eigene CA** (`--mode internal`, Standard) | `https://ylm.firma.local` | Caddy mit interner Zertifizierungsstelle; Stammzertifikat per GPO/Intune verteilen | internes Netz, ZTNA ohne eigene PKI |
| 2 | **Intern, eigenes Zertifikat** (`--mode cert`) | `https://ylm.firma.de` | Zertifikat der Firmen-PKI oder ein gekauftes | wer schon eine PKI hat |
| 3 | **Reverse Proxy / ZTNA-Connector** (`--mode proxy`) | Adresse des Proxys | macht der Proxy (nginx, Traefik, Cloudflare Tunnel, Entra Private Access, Zscaler …) | wer Zugänge zentral veröffentlicht |
| 4 | Öffentlich mit Let's Encrypt (`--mode https`) | `https://ylm.example.com` | automatisch | nur wenn der Server bewusst aus dem Internet erreichbar sein soll |
| 5 | Lokal auf dem Admin-PC (`install.ps1`, Standard) | `https://localhost` | Caddy mit interner CA, Stammzertifikat trägt das Skript in Windows ein | Ausprobieren, Einzelplatz |
| 6 | Lokal ohne HTTPS (`-Mode local` bzw. `--mode local`) | `http://localhost:8080` | keins | nur zum kurzen Ausprobieren |

Passkeys und Entra funktionieren außerhalb von `localhost` nur über HTTPS mit einem Zertifikat, dem der Browser vertraut. Deshalb gibt es auf einem Server immer HTTPS, auch intern.

Was in jedem Fall gilt:

- Die Plattform braucht **ausgehend** HTTPS zu `login.microsoftonline.com`, `graph.microsoft.com` und (für Updates) `ghcr.io`/`api.github.com`. **Eingehend** braucht es nur den Zugang der Admin-PCs. Entra ruft die Plattform nie selbst auf; die Umleitung nach der Anmeldung läuft über den Browser des Admins. Deshalb reicht ein interner DNS-Name.
- Die Agents verbinden sich ausgehend vom Admin-PC zur Plattform (WebSocket unter `/hubs/`). Über ZTNA muss diese Verbindung ebenfalls durchgehen.
- Die Datenbank lauscht nie nach außen, der Server-Port 8080 nur auf `127.0.0.1` (änderbar mit `YLM_BIND`).

### 1.1 Lokal auf dem Admin-PC (Windows)

Voraussetzung: [Docker Desktop](https://www.docker.com/products/docker-desktop/) ist installiert und gestartet. Dann in PowerShell (keine Adminrechte nötig):

```powershell
irm https://raw.githubusercontent.com/PanPakaPancake/Yubikey-Lifecycle-Manager/main/install.ps1 | iex
```

Das Skript

1. legt `%USERPROFILE%\YubikeyLifecycleManager` an und erzeugt dort die `.env` mit zufälligem Datenbank-Passwort, Updater-Geheimnis und Passphrase für die Sicherungen,
2. lädt `docker-compose.yml` und die Dateien in `deploy/` vom neuesten Release sowie die fertigen Images und startet alles,
3. trägt das Stammzertifikat der internen Zertifizierungsstelle von Caddy in den Zertifikatspeicher des Computers ein (eine **UAC-Abfrage**, bitte bestätigen). Damit vertrauen Browser und Agent-Dienst der Adresse `https://localhost`. Die Datei liegt zusätzlich als `ylm-root-ca.crt` im Installationsordner.
4. zeigt am Ende die **Passphrase** (in den Passwortmanager übernehmen) und das **Setup-Token** und öffnet `https://localhost/setup`. Weiter mit [Abschnitt 2](#2-einrichtung-einmalig).

`docker compose ps` im Installationsordner zeigt danach `server`, `db`, `backup`, `updater` und `caddy`. Wurde die UAC-Abfrage abgelehnt, das Zertifikat später als Administrator eintragen: `certutil -addstore Root "$env:USERPROFILE\YubikeyLifecycleManager\ylm-root-ca.crt"`.

Port 8080 ist auch hier nur der interne Port des Servers (`http://localhost:8080`, ohne HTTPS). Für Browser und Agent gilt `https://localhost`.

Anderer Ordner oder andere Variante: `& ([scriptblock]::Create((irm https://raw.githubusercontent.com/PanPakaPancake/Yubikey-Lifecycle-Manager/main/install.ps1))) -Dir D:\ylm -Mode internal -Domain ylm.firma.local` (Varianten wie bei `install.sh`, eigenes Zertifikat mit `-Mode cert -Cert ylm.crt -Key ylm.key`, ohne HTTPS mit `-Mode local`, bestimmte Version mit `-Version v0.13.0`).

### 1.2 Server im internen Netz (empfohlen)

Voraussetzungen:

- Linux-Server oder VM (z. B. Debian 12/13 oder Ubuntu 24.04), Zugang per SSH mit `sudo`
- Interner DNS-Eintrag, z. B. `ylm.firma.local`, zeigt auf den Server
- Port **443** (und 80 für die Umleitung) aus dem Admin-Netz bzw. vom ZTNA-Connector erreichbar
- Docker muss nicht vorinstalliert sein; das Skript bietet die Installation über `get.docker.com` an

```bash
curl -fsSL https://raw.githubusercontent.com/PanPakaPancake/Yubikey-Lifecycle-Manager/main/install.sh | sudo bash
```

Das Skript fragt nach der Variante und dem DNS-Namen, legt `/opt/ylm` mit `.env` an (Rechte `600`), startet die Dienste samt Caddy und zeigt Passphrase und Setup-Token. Danach `https://ylm.firma.local/setup` öffnen und mit [Abschnitt 2](#2-einrichtung-einmalig) weitermachen.

**Variante 1, interne CA:** Caddy erzeugt eine eigene Zertifizierungsstelle und stellt damit das Serverzertifikat aus (verlängert es auch selbst). Das Skript legt das Stammzertifikat als `/opt/ylm/ylm-root-ca.crt` ab. Es muss auf allen Admin-PCs als vertrauenswürdige Stammzertifizierungsstelle installiert sein, sonst warnt der Browser und der Agent verbindet sich nicht:

- **GPO:** Computerkonfiguration → Richtlinien → Windows-Einstellungen → Sicherheitseinstellungen → Richtlinien für öffentliche Schlüssel → Vertrauenswürdige Stammzertifizierungsstellen → Importieren.
- **Intune:** Geräte → Konfiguration → Vorlage „Vertrauenswürdiges Zertifikat“ (Windows 10 und höher), Zielspeicher „Computerzertifikatspeicher – Stamm“.
- **Einzelner PC:** als Administrator `certutil -addstore Root ylm-root-ca.crt`.

Die CA liegt im Volume `caddy-data` und bleibt bei Updates erhalten. Das Stammzertifikat ist 10 Jahre gültig.

**Variante 2, eigenes Zertifikat:** Zertifikat (PEM, mit Zwischenzertifikaten) und unverschlüsselten Schlüssel mitgeben. Das Skript kopiert sie nach `/opt/ylm/certs/ylm.crt` und `ylm.key`:

```bash
sudo bash install.sh --mode cert --domain ylm.firma.de --cert ylm.crt --key ylm.key
```

Erneuern: neue Dateien nach `certs/` kopieren (gleiche Namen), dann `docker compose restart caddy`.

Ohne Rückfragen: `… | sudo bash -s -- --mode internal --domain ylm.firma.local --yes`. Weitere Optionen: `--dir PFAD`, `--version v0.7.0`, `--url https://…`, `--bind 10.0.0.5` (Caddy bzw. Port 8080 nur auf dieser Adresse). Die Variante lässt sich später umstellen, indem man das Skript mit einem anderen `--mode` erneut ausführt; Daten und `.env` bleiben erhalten.

Empfehlungen für den Server:

- In der Firewall nur SSH (aus dem Admin-Netz) und 80/443 (aus dem Admin-Netz bzw. vom ZTNA-Connector) zulassen.
- SSH nur mit Schlüssel, automatische Sicherheitsupdates des Betriebssystems einschalten (z. B. `unattended-upgrades`).
- Die Sicherungen in `/opt/ylm/backups` regelmäßig auf einen anderen Rechner kopieren (siehe [1.6](#16-datensicherung-und-wiederherstellung)).

**Variante 4, öffentlich mit Let's Encrypt:** `--mode https --domain ylm.example.com`. Dafür muss der öffentliche DNS-Eintrag auf den Server zeigen und Port 80/443 aus dem Internet offen sein. Nur wählen, wenn das gewollt ist; dann zusätzlich den Zugang beschränken (z. B. Firewall auf bekannte Adressen).

### 1.3 Hinter einem Reverse Proxy oder ZTNA-Connector

Läuft schon nginx, Traefik o. ä. oder veröffentlicht ein ZTNA-Dienst die Plattform (Cloudflare Tunnel, Entra Private Access, Zscaler Private Access …), im Skript Variante 3 wählen (oder `--mode proxy --url https://ylm.firma.de`). Caddy bleibt dann aus. Das Skript fragt, ob der Proxy auf demselben Server läuft; sonst lauscht Port 8080 auf der internen Adresse (`YLM_BIND`, z. B. `10.0.0.5:8080`).

Der Proxy leitet HTTPS auf Port 8080 weiter, setzt `X-Forwarded-Proto` und `X-Forwarded-Host` und lässt WebSockets durch (Agent-Verbindung unter `/hubs/`, Zeitlimit mindestens 5 Minuten). Beispiel nginx:

```nginx
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $connection_upgrade;   # map $http_upgrade $connection_upgrade { default upgrade; '' close; }
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-Host $host;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_read_timeout 300s;
}
```

ZTNA-Hinweise:

- `YLM_PUBLIC_URL` ist die Adresse, die Browser und Agents über den ZTNA-Zugang aufrufen. Unter genau dieser Adresse muss auch die Umleitungs-URI der Entra-App stehen (setzt der Setup-Assistent).
- Vorgeschaltete Anmeldung des ZTNA-Dienstes (z. B. Cloudflare Access) ist gut, darf aber die Agent-Verbindung nicht blockieren: Der Agent kann keine interaktive Anmeldung. Entweder `/hubs/agent` und `/api/agent/` (Kopplung, Updates) per Service-Token oder Geräteprüfung freigeben oder die Agents über den Geräte-Client des ZTNA-Dienstes verbinden.
- Der Server übernimmt Forwarded-Header (Client-IP für Audit-Log und Anmeldebremse) nur von Loopback und privaten Netzen (10/8, 172.16/12, 192.168/16, 100.64/10, fc00::/7). Kommt der Connector von einer anderen Adresse, diese in `.env` eintragen: `YLM_TRUSTED_PROXIES=203.0.113.10, 2001:db8::/32` (`*` vertraut allen, nicht empfohlen). Port 8080 sollte nie direkt aus dem Internet erreichbar sein.

### 1.4 Ohne Skript installieren

```bash
mkdir -p /opt/ylm/deploy && cd /opt/ylm
base=https://raw.githubusercontent.com/PanPakaPancake/Yubikey-Lifecycle-Manager/main
for f in docker-compose.yml deploy/Caddyfile deploy/backup.sh .env.example; do curl -fsSL "$base/$f" -o "$f"; done
cp .env.example .env && nano .env   # POSTGRES_PASSWORD, UPDATER_TOKEN (openssl rand -hex 32), YLM_PUBLIC_URL, ggf. COMPOSE_PROFILES=https und YLM_DOMAIN
docker compose up -d
docker compose logs server | grep Setup-Token
```

Beim ersten Start einer leeren Datenbank meldet Entity Framework einmal einen Fehler beim Lesen der Migrationstabelle. Das ist normal; danach werden die Tabellen angelegt.

### 1.5 Eigene Anpassungen

`docker-compose.yml`, `deploy/Caddyfile` und `deploy/backup.sh` gehören zur Version und werden beim erneuten Ausführen des Installationsskripts ersetzt (die alte Fassung bleibt als `.bak`). Bitte dort nichts ändern:

- **Einstellungen** in `.env` (Erklärung aller Werte in `.env.example`), danach `docker compose up -d`.
- **Ergänzungen** in `docker-compose.override.yml` im selben Ordner; Docker Compose liest sie automatisch mit. Beispiel:

  ```yaml
  services:
    server:
      environment:
        Ylm__TrustedProxies__1: "203.0.113.10"
  ```

- **Eigenes Zertifikat**: Variante 2 in [1.2](#12-server-im-internen-netz-empfohlen), keine eigene Caddyfile mehr nötig.

Den Ordner der Installation nicht umbenennen, wenn `.env` kein `COMPOSE_PROJECT_NAME` enthält: Docker leitet die Namen der Volumes sonst vom Ordnernamen ab und startet mit leeren Daten.

### 1.6 Datensicherung und Wiederherstellung

Der Dienst `backup` sichert täglich um 02:30 (`BACKUP_TIME`) die Datenbank und das Volume `data` in **ein** Archiv in `backups/` und löscht Sicherungen, die älter als 14 Tage sind (`BACKUP_KEEP_DAYS`). Das Volume `data` enthält App-Zertifikat, Data-Protection-Schlüssel und Geheimnisse. Ohne diese Schlüssel sind Zertifikat, feste Profil-PINs, SMTP-Passwort und Anmelde-Cookies nicht mehr lesbar. Deshalb gehören beide Teile immer zusammen.

**Verschlüsselung:** Mit `BACKUP_PASSPHRASE` in `.env` (legt das Installationsskript an, auch bei bestehenden Installationen) wird das Archiv mit AES-256 verschlüsselt (`ylm-JJJJMMTT-HHMMSS.tar.gz.enc`, OpenSSL-Format, Schlüssel per PBKDF2-SHA256 mit 600 000 Runden). Damit kann eine Kopie außer Haus nicht mehr als Generalschlüssel für alle Tenants missbraucht werden. Die Passphrase **zusätzlich im Passwortmanager** ablegen: Ist der Server weg, ist sie sonst mit ihm verloren. Ohne Passphrase sind die Archive unverschlüsselt (`.tar.gz`); das Protokoll des Dienstes weist darauf hin.

**Schlüsselschutz:** Mit `YLM_DATA_PROTECTION_KEY` in `.env` verschlüsselt die Plattform ihre Data-Protection-Schlüssel im Volume `data` (AES-256-GCM). Wer nur das Volume oder eine unverschlüsselte Sicherung in die Hände bekommt, kann App-Zertifikat, SMTP-Passwort und Webhook-Secrets dann nicht entschlüsseln. Das Installationsskript legt den Wert an, bei bestehenden Installationen beim erneuten Ausführen; beim nächsten Start verschlüsselt die Plattform vorhandene Schlüssel einmalig. Den Stand zeigt **Globale Einstellungen → Schlüsselschutz**. Verschlüsselte Sicherungen enthalten den Wert (`dp-key.txt`), eine Wiederherstellung braucht also nur die Passphrase; `restore` meldet, falls er in `.env` übernommen werden muss. Unverschlüsselte Sicherungen enthalten ihn nicht. Den Wert nie ändern, solange die Schlüssel damit verschlüsselt sind: Mit einem anderen Wert startet die Plattform, kann aber Zertifikat und Geheimnisse nicht lesen.

```bash
docker compose exec backup sh /backup.sh now        # sofort sichern
docker compose exec backup sh /backup.sh list       # vorhandene Sicherungen (verschlüsselt/unverschlüsselt)
```

Wiederherstellen (gleiche oder neuere Version der Plattform):

```bash
docker compose stop server
docker compose exec backup sh /backup.sh restore ylm-20261119-023000.tar.gz.enc
docker compose start server
```

Auf einem neuen Server mit anderer Passphrase die alte mitgeben: `docker compose exec -e BACKUP_PASSPHRASE='…' backup sh /backup.sh restore DATEI`. Von Hand entschlüsseln: `openssl enc -d -aes-256-cbc -pbkdf2 -iter 600000 -md sha256 -in DATEI.enc -out DATEI.tar.gz`. Ältere, unverschlüsselte Sicherungen lassen sich weiter einspielen.

Eine Sicherung von einem anderen Rechner vorher nach `backups/` kopieren.

**Kopie außer Haus (empfohlen):** Liegen die Sicherungen nur auf dem Server, sind sie mit ihm weg. Der Dienst `backup-offsite` kopiert jede neue Sicherung per [rclone](https://rclone.org/overview/) an ein externes Ziel, z. B. S3 (auch MinIO, Wasabi, Hetzner Object Storage), Azure Blob Storage, eine SMB-Freigabe, SFTP oder WebDAV/Nextcloud. Er ist aus, solange `BACKUP_REMOTE` leer ist.

1. Ziel einmalig einrichten (fragt Typ, Adresse und Zugangsdaten ab und speichert sie in `rclone/rclone.conf`, nur für root lesbar halten):
   ```bash
   docker compose run --rm backup-offsite config
   docker compose run --rm backup-offsite lsd NAME:     # Verbindung testen
   ```
2. In `.env` das Ziel eintragen, z. B. `BACKUP_REMOTE=s3:firma-backups/ylm`, dann `docker compose up -d`.
3. Prüfen: `docker compose exec backup-offsite sh /offsite.sh now` kopiert sofort, `… sh /offsite.sh list` zeigt die Sicherungen am Ziel, `docker compose logs backup-offsite` das Protokoll.

Der Dienst prüft alle 60 Minuten (`BACKUP_OFFSITE_INTERVAL`), kopiert nur fertige Sicherungen und überschreibt oder löscht am Ziel nichts. Mit `BACKUP_REMOTE_KEEP_DAYS` löscht er dort Sicherungen, die älter sind. Besser ist eine Aufbewahrungsregel am Ziel selbst (z. B. S3 Object Lock oder unveränderlicher Azure-Speicher), dann kann auch ein Angreifer mit Zugriff auf den Server die Kopien nicht löschen. Die Zugangsdaten für das Ziel sollten nur Schreiben erlauben, nicht Löschen. Weil die Archive mit `BACKUP_PASSPHRASE` verschlüsselt sind, sieht der Speicheranbieter keine Inhalte.

Alternativen ohne rclone: `BACKUP_DIR` auf eine eingebundene Netzwerkfreigabe legen (z. B. per `/etc/fstab` gemountetes SMB/NFS), oder von einem anderen Rechner per Cron abholen: `rsync -a root@ylm-server:/opt/ylm/backups/ /srv/ylm-backups/`. Bei Installationen vor Version 0.14.4 kommt der Dienst erst mit dem erneuten Lauf des Installationsskripts dazu (Abschnitt 1.9, Installationsdateien auffrischen).

### 1.6a App-Zertifikat

Mit dem App-Zertifikat meldet sich die Plattform in jedem angebundenen Tenant bei Microsoft Graph an. Es ist zwei Jahre gültig. **Globale Einstellungen → App-Zertifikat** zeigt Ablaufdatum und Zustand; ab 30 Tagen vor dem Ablauf erscheint es auch unter „Handlungsbedarf“ in der Übersicht, im Audit-Log und als Ereignis „App-Zertifikat läuft bald ab“ für Webhooks und Mail-Alarme (Gruppe „Plattform“).

- **Automatische Erneuerung** (Standard, `YLM_CERT_AUTO_RENEW=true`): 30 Tage vor dem Ablauf erzeugt die Plattform ein neues Zertifikat und hängt es per Graph `addKey` an ihre eigene App-Registrierung. Den Nachweis signiert sie mit dem noch gültigen Zertifikat; ein zusätzliches Recht braucht die App dafür nicht. Erst wenn Entra mit dem neuen Zertifikat Token ausgibt, schaltet sie um. Das alte läuft in Entra von selbst ab. Schlägt es fehl, versucht sie es alle 6 Stunden erneut und warnt wöchentlich, in der letzten Woche täglich. „Jetzt erneuern“ startet die Erneuerung sofort.
- **Von Hand** (App-Registrierung per PowerShell-Skript angelegt, Zertifikat schon abgelaufen, automatische Erneuerung abgeschaltet): „Neues Zertifikat von Hand vorbereiten“, `.cer` herunterladen, im Entra Admin Center unter App-Registrierungen → YLM-App → Zertifikate und Geheimnisse hochladen, dann „Jetzt aktivieren“.
- Nach einem Wechsel sofort eine Sicherung machen (`backup.sh now`): Ältere Sicherungen enthalten nur das alte Zertifikat.

### 1.7 Umzug, z. B. vom Admin-PC auf einen VPS

1. Alte Installation: `docker compose exec backup sh /backup.sh now`, Archiv aus `backups\` kopieren.
2. Neue Installation per Skript anlegen (1.2) und das Archiv nach `/opt/ylm/backups/` kopieren. Bei verschlüsselten Sicherungen die alte Passphrase bereithalten.
3. Wiederherstellen wie in 1.6. Meldet `restore` einen anderen Schlüsselschutz, den angezeigten Wert `YLM_DATA_PROTECTION_KEY` in die neue `.env` übernehmen. Die Plattform läuft danach mit allen Daten unter der neuen Adresse aus `YLM_PUBLIC_URL`.
4. **Entra:** In der App-Registrierung der Plattform (Heim-Tenant → App-Registrierungen → „Yubikey Lifecycle Manager …“ → Authentifizierung) die neuen Umleitungs-URIs `https://<neu>/signin-oidc` und `https://<neu>/api/tenants/consent-callback` ergänzen.
5. **Lokale Benutzer** mit Passkey brauchen einen neuen Einrichtungslink (Passkeys gehören zur Adresse), **Agents** einen neuen Kopplungscode.
6. Alte Installation stoppen: `docker compose down` (Volumes bleiben erhalten, bis sie mit `down -v` gelöscht werden).

### 1.8 Einstellungen (Umgebungsvariablen)

In `.env`:

| Variable | Standard | Bedeutung |
|---|---|---|
| `POSTGRES_PASSWORD` | – | Datenbank-Passwort (Pflicht, nach der Installation nicht mehr ändern) |
| `YLM_PUBLIC_URL` | aus der Einrichtung | Adresse für Browser, Entra und Agents |
| `YLM_MODE` | – | gewählte Variante (nur Information; umstellen unter **Adresse und Zertifikat** oder per Installationsskript) |
| `COMPOSE_PROFILES` | leer | `https` schaltet Caddy ein |
| `YLM_DOMAIN` | – | DNS-Name für Caddy |
| `YLM_DOMAIN_ALIASES` | leer | weitere Namen, auf die Caddy antwortet (Leerzeichen-getrennt), z. B. die alte Adresse nach einem Umzug |
| `YLM_CADDY_TLS` | leer | `tls internal` (interne CA), `tls /certs/ylm.crt /certs/ylm.key` (eigenes Zertifikat), `import dns-<anbieter>` (Let's Encrypt per DNS), leer oder `tls <E-Mail>` = Let's Encrypt |
| `YLM_HTTPS_BIND` | `0.0.0.0` | Adresse, auf der Caddy seine Ports öffnet (`127.0.0.1` = nur dieser PC) |
| `YLM_HTTPS_PORT`, `YLM_HTTP_PORT` | `443`, `80` | Ports von Caddy auf dem Host |
| `YLM_ACME_EMAIL` | leer | Kontakt für Let's Encrypt bei der DNS-Prüfung |
| `YLM_DNS_PROVIDER`, `YLM_DNS_*` | – | DNS-Anbieter und Zugangsdaten für Let's Encrypt per DNS (Abschnitt 1.10) |
| `YLM_BIND` | `127.0.0.1:8080` | Adresse, auf der der Server-Port lauscht |
| `YLM_TRUSTED_PROXIES` | private Netze | Proxys/Connectoren, deren Forwarded-Header gelten (Komma-Liste) |
| `YLM_AUTO_REFRESH` | `04:00` | Uhrzeit der täglichen Sicherheitsupdates der Container (`off` = aus) |
| `UPDATER_TOKEN` | leer | Geheimnis für das Update per Klick; leer = aus |
| `YLM_VERSION` | `latest` | Version des Server-Images festhalten |
| `BACKUP_TIME`, `BACKUP_KEEP_DAYS`, `BACKUP_DIR` | `02:30`, `14`, `./backups` | Datensicherung (`BACKUP_TIME=off` schaltet sie ab) |
| `BACKUP_PASSPHRASE` | vom Skript erzeugt | verschlüsselt die Sicherungen; leer = unverschlüsselt |
| `BACKUP_REMOTE`, `BACKUP_REMOTE_KEEP_DAYS`, `BACKUP_OFFSITE_INTERVAL` | leer, `0`, `60` | externe Kopie der Sicherungen per rclone (Abschnitt 1.6); `0` = am Ziel nichts löschen |
| `YLM_UPDATE_BACKUP` | `on` | vor jedem Update per Klick sichern und bei einem Fehlstart zurückrollen (Abschnitt 1.9); `off` = ohne Sicherung |
| `YLM_UPDATE_VERIFY` | `warn` | Signatur des neuen Images vor dem Update prüfen (Abschnitt 1.9): `require` = ohne gültige Signatur kein Update, `off` = nicht prüfen |
| `YLM_METRICS_TOKEN` | leer | schaltet `/metrics` (Prometheus) ein, Abschnitt 1.9a |
| `YLM_CERT_AUTO_RENEW` | `true` | App-Zertifikat selbst erneuern (sonst nur warnen) |
| `YLM_REQUIRE_PHISHING_RESISTANT` | `false` | zusätzlich die Anmeldemethode der Admins prüfen. Standard aus: das regelt der Tenant-Betreiber in Entra (Bedingter Zugriff, Authentifizierungsstärke „Phishing-resistente MFA“) |
| `YLM_ACCEPTED_AMR` | `fido` | bei eingeschalteter Prüfung akzeptierte Anmeldemethoden laut Microsoft-Token (Komma-Liste); abgelehnte Methode steht auf der Anmeldeseite |
| `TZ` | `Europe/Berlin` | Zeitzone |

Weitere Einstellungen des Servers über `docker-compose.override.yml` (`services.server.environment`):

| Variable | Standard | Bedeutung |
|---|---|---|
| `Ylm__DefaultSyncIntervalMinutes` | 60 | Sync-Intervall für neue Tenants |
| `Ylm__OffboardingRetentionDays` | 30 | Aufbewahrung nach dem Offboarding |
| `Ylm__RecentSignInMinutes` | 15 | Kritische Aktionen (Benutzer, Rollen, API-Schlüssel, Anmeldeverfahren, Benachrichtigungsziele, Hosting, App-Zertifikat, Offboarding) verlangen eine so frische Anmeldung, sonst fragt die Oberfläche erneut nach, 0 = aus |
| `Ylm__AgentInactiveDays` | 90 | Agents ohne Kontakt seit so vielen Tagen automatisch entkoppeln (z. B. ausgemusterte PCs), 0 = aus |
| `Ylm__AppCertificateRenewalDays` | 30 | so viele Tage vor dem Ablauf warnen und erneuern |
| `Ylm__UpdateCheckEnabled` | true | Auf GitHub nach neuen Versionen suchen |
| `Ylm__AuditAnchorHours` | 24 | Abstand der Audit-Log-Anker in Stunden (Abschnitt 5a), `0` = aus |

### 1.9 Updates

**Globale Einstellungen → Version und Updates** zeigt die installierte und die neueste Version (GitHub-Releases, Prüfung alle 6 Stunden). Ein Punkt neben „Globale Einstellungen“ weist Owner auf ein Update hin.

- **Update per Klick:** Der Container `updater` holt das neue Server-Image, startet den Server neu und bringt danach auch Updater, Caddy und Datensicherung auf denselben Stand. Das Protokoll steht in der Oberfläche. Nur dieser Container hat Zugriff auf den Docker-Socket, der Server selbst nicht. Das Installationsskript setzt dafür `UPDATER_TOKEN`; ohne Token nimmt der Updater keine Aufträge an.
- **Sicherung und Rollback:** Vor jedem Update per Klick legt der Updater über den Dienst `backup` eine Sicherung an (wie `backup.sh now`, Name im Protokoll). Schlägt sie fehl, bricht das Update ab, bevor etwas geändert wird. Nach dem Neustart wartet der Updater bis zu 5 Minuten, bis der neue Server über `/healthz` meldet, dass er läuft und die Datenbank erreicht. Kommt er nicht hoch (z. B. weil eine Datenbank-Migration scheitert), stoppt der Updater ihn, spielt die Sicherung von vor dem Update ein und startet die vorige Version wieder. Das Protokoll in der Oberfläche zeigt jeden Schritt. Abschalten mit `YLM_UPDATE_BACKUP=off` in `.env`. Die neue Sicherungslogik steckt im Updater-Image und greift damit ab dem Update, das nach dieser Version kommt.
- **Signierte Images:** Ab Version 0.14.4 signiert die Release-Pipeline Server-, Updater- und Caddy-Image mit [cosign](https://docs.sigstore.dev/) ohne eigenen Schlüssel (GitHub OIDC, Eintrag im öffentlichen Transparenzlog Rekor) und hängt eine SBOM (Paketliste) sowie einen Herkunftsnachweis (SLSA-Provenance) an. Der Updater prüft vor dem Neustart, ob das geladene Image von den Workflows „Release“ oder „Sicherheits-Neubau“ dieses Repositorys stammt. Standard `YLM_UPDATE_VERIFY=warn`: Ergebnis steht im Protokoll, das Update läuft auch ohne Bestätigung weiter (ältere Versionen sind unsigniert, ohne Zugang zu `*.sigstore.dev` scheitert die Prüfung). Mit `require` bricht das Update ohne gültige Signatur ab. Von Hand prüfen:
  ```bash
  cosign verify ghcr.io/panpakapancake/yubikey-lifecycle-manager:0.14.4 \
    --certificate-oidc-issuer https://token.actions.githubusercontent.com \
    --certificate-identity-regexp '^https://github.com/PanPakaPancake/Yubikey-Lifecycle-Manager/\.github/workflows/(release|rebuild)\.yml@'
  docker buildx imagetools inspect ghcr.io/panpakapancake/yubikey-lifecycle-manager:0.14.4 --format '{{ json .SBOM }}'   # SBOM
  ```
- **Rollback von Hand:** Fällt ein Fehler erst später auf, gleicher Weg von Hand: `docker compose stop server`, `docker compose exec backup sh /backup.sh restore <Sicherung von vor dem Update>`, dann in `.env` `YLM_VERSION=<vorige Version>` setzen und `docker compose up -d`. Danach `YLM_VERSION` wieder entfernen, sonst bleibt die Version festgehalten.
- **Installationsdateien auffrischen:** Das Update per Klick tauscht nur Images aus. Neue Versionen können aber auch `docker-compose.yml` und die Dateien in `deploy/` ändern (z. B. neue Dienste). Dafür das Installationsskript gelegentlich mit demselben Befehl wie bei der Installation erneut ausführen; es behält `.env` und alle Daten und aktualisiert Dateien und Images. Ohne Skript: neue Dateien wie in [1.4](#14-ohne-skript-installieren) laden, dann `docker compose pull && docker compose up -d`.
- **Agents:** Jedes Server-Image bringt das passende Agent-MSI mit. „Mein Agent“ bietet es zum Download an (dasselbe MSI hängt am GitHub-Release), und verbundene Agents installieren neue Versionen innerhalb von 4 Stunden selbst (still per msiexec, Prüfsumme wird geprüft). Vor der Installation beendet der Dienst die Tray-Apps und startet sie danach in denselben Benutzersitzungen neu.
  - **Vorgabe:** Globale Einstellungen → Version und Updates → **Agent-Updates**: „Automatisch, am PC abschaltbar“ (Standard), „Immer automatisch“ oder „Keine automatischen Updates“. Darunter steht die Liste aller Agents mit Version, Auto-Update und letztem Fehler.
  - **Am PC:** Tray → **Einstellungen**: „Mit Windows starten“ (pro Benutzer), „Updates automatisch installieren“ (für den PC, Bestätigung als Administrator per UAC), „Jetzt nach Updates suchen“. „Jetzt aktualisieren“ gibt es auch unter **Mein Agent** in der Weboberfläche.
  - **Fehlersuche:** Jede Prüfung steht im Agent-Log (`Update: …`), das msiexec-Protokoll unter `C:\ProgramData\YubikeyLifecycleManager\Agent\updates\install-<Version>.log` (nur für Administratoren lesbar). Nach einem Fehler versucht der Agent es nach 30 Minuten erneut.
  - `"Agent": { "AutoUpdate": false }` in der `appsettings.json` des Agents setzt den Standard der lokalen Einstellung auf „aus“ (z. B. für Images).
- **Sicherheitsupdates der Container:** Unabhängig von neuen Versionen lädt der Updater täglich um `YLM_AUTO_REFRESH` (Standard 04:00, nach der Sicherung) alle Images der installierten Version neu und erstellt geänderte Container neu, auch sich selbst (über einen kurzlebigen Hilfscontainer `<projekt>-refresh`). Die Plattform ist dabei kurz nicht erreichbar. „Jetzt einspielen“ unter **Version und Updates** startet es sofort; dort stehen Zeitpunkt und Ergebnis des letzten Laufs.
  - **Woher die Patches kommen:** Der Workflow „Sicherheits-Neubau“ prüft täglich die veröffentlichten Images mit Trivy. Bei behebbaren HIGH/CRITICAL-Schwachstellen und ohnehin jeden Montag baut er Server- und Updater-Image der neuesten Version ohne Cache auf den aktuellen Basis-Images neu und veröffentlicht sie unter demselben Tag. PostgreSQL kommt als offizielles Image (`postgres:16`), dessen Patches der Updater ebenfalls lädt; das Caddy-Image (mit DNS-Anbietern) baut der Workflow wie Server und Updater neu. Die CI scannt jeden Build und schlägt bei behebbaren CRITICAL-Funden fehl; Dependabot schlägt wöchentlich neue Basis-Images, Pakete und Actions vor.
  - **Schlankes Server-Image:** Der Server läuft auf `aspnet:10.0-noble-chiseled-extra` (nur .NET-Laufzeit, ICU, Zeitzonen; keine Shell, kein Paketmanager). `docker compose exec server sh` gibt es daher nicht mehr; Protokolle wie gewohnt mit `docker compose logs server`.
  - **Der Host:** Kernel (z. B. Schwachstellen im TCP-Stack), Docker Engine und Systembibliotheken des Servers teilen sich alle Container, sie aktualisiert kein Container-Update. Auf Debian/Ubuntu richtet das Installationsskript dafür `unattended-upgrades` ein (abschaltbar mit `--no-host-updates`). Nach Kernel-Updates braucht der Server einen Neustart: entweder von Hand in einem Wartungsfenster (`/var/run/reboot-required` zeigt es an) oder automatisch mit `Unattended-Upgrade::Automatic-Reboot "true";` und `Unattended-Upgrade::Automatic-Reboot-Time "04:30";` in `/etc/apt/apt.conf.d/50unattended-upgrades`. Docker startet die Plattform danach von selbst. Unter Windows hält Docker Desktop seinen Linux-Kernel selbst aktuell: Docker Desktop und Windows-Updates bitte aktuell halten (`wsl --update`).
- Die Updateprüfung lässt sich mit `Ylm__UpdateCheckEnabled=false` abschalten (z. B. ohne Internetzugang).
- Nicht `docker compose up --build` verwenden: Das ersetzt das Release-Image durch einen lokalen Build und blockiert so spätere Updates. Lokale Builds nur in der Entwicklung (Abschnitt 6).

### 1.9a Überwachung (Healthcheck und Metriken)

- **`/healthz`** (ohne Anmeldung) antwortet mit `200` und `{"status":"ok","version":"…","database":"ok"}`, wenn der Server läuft und die Datenbank erreicht. Ist die Datenbank weg, kommt `503` mit `"database":"unreachable"`. Docker nutzt den Endpunkt als Healthcheck des Containers (`docker compose ps` zeigt `healthy`), der Updater beim Update. Für ein externes Monitoring (Uptime Kuma, PRTG, Checkmk …) reicht eine HTTP-Prüfung auf `https://<Adresse>/healthz` mit Erwartung `200`.
- **`/metrics`** liefert Kennzahlen im Prometheus-Format. Der Endpunkt ist aus, bis `YLM_METRICS_TOKEN` in `.env` gesetzt ist (z. B. `openssl rand -hex 32`, danach `docker compose up -d`). Abruf mit `Authorization: Bearer <Token>`, in Prometheus per `authorization: { credentials: <Token> }` in der Scrape-Konfiguration.

| Metrik | Bedeutung |
|---|---|
| `ylm_info{version}` | installierte Version |
| `ylm_up_database` | 1, wenn die Datenbank erreichbar ist |
| `ylm_agents_connected` | gerade verbundene Agents |
| `ylm_tenants`, `ylm_tenants_sync_failed` | angebundene Tenants, davon mit fehlgeschlagenem letztem Entra-Sync |
| `ylm_tenant_last_sync_age_seconds` | Sekunden seit dem ältesten letzten Sync (Alarm, wenn deutlich über dem Sync-Intervall) |
| `ylm_keys{status}` | YubiKeys im Inventar je Status |
| `ylm_webhook_deliveries{status}` | Webhook-Zustellungen `pending` (noch offen) und `failed` (endgültig gescheitert) |
| `ylm_process_start_time_seconds`, `ylm_process_working_set_bytes` | Startzeit und Arbeitsspeicher des Servers |

### 1.10 Adresse und Zertifikat ändern

**Globale Einstellungen → Adresse und Zertifikat** (Owner) ändert Betriebsart, DNS-Name, Ports und Zertifikat ohne Kommandozeile. Der Server schreibt `.env` nicht selbst: das übernimmt der Updater in einem Hilfscontainer `<projekt>-hosting`. Er sichert `.env` nach `.env.bak`, prüft die Compose- und die Caddy-Konfiguration (Zertifikat und Schlüssel passen, DNS-Anbieter bekannt) und erstellt die Container neu. Schlägt etwas fehl, stellt er den vorigen Stand wieder her; das Protokoll steht in der Oberfläche.

- **Betriebsarten:** „HTTPS (mitgeliefert)“ (Caddy, empfohlen, auch auf dem eigenen PC mit `localhost`), „Eigener Reverse Proxy / ZTNA“ und „Nur auf diesem PC“ (ohne HTTPS). Neue Windows-Installationen laufen standardmäßig unter `https://localhost` mit der internen Zertifizierungsstelle; das Installationsskript trägt deren Stammzertifikat per UAC in Windows ein, damit Browser und Agent-Dienst ihm vertrauen.
- **Zertifikate:**
  - *Interne Zertifizierungsstelle:* Caddy stellt das Zertifikat selbst aus und erneuert es. Das Stammzertifikat gibt es unter „Stammzertifikat herunterladen“; per GPO/Intune als vertrauenswürdige Stammzertifizierungsstelle verteilen.
  - *Eigenes Zertifikat:* PEM mit Zwischenzertifikaten plus privater Schlüssel ohne Passwort, auch Wildcard (`*.firma.de`). Die Plattform prüft, dass beide zusammenpassen, gültig sind und für alle Namen gelten. Aus einer `.pfx`: `openssl pkcs12 -in ylm.pfx -nokeys -out ylm.crt` und `openssl pkcs12 -in ylm.pfx -nocerts -nodes -out ylm.key`.
  - *Let's Encrypt:* braucht einen öffentlichen DNS-Eintrag auf den Server und Port 80 aus dem Internet.
  - *Let's Encrypt per DNS:* auch für interne Server und andere Ports. Caddy legt für die Prüfung kurz einen TXT-Eintrag `_acme-challenge` an. Unterstützt: Cloudflare, Hetzner, IONOS, netcup, Azure DNS, AWS Route 53, DigitalOcean (Caddy-Image `yubikey-lifecycle-manager-caddy`, siehe `caddy/Dockerfile`). Das API-Token braucht nur Rechte auf die betroffene Zone. Die Zugangsdaten liegen in `.env`; die Oberfläche zeigt nur, ob sie gesetzt sind.
- **Neue Adresse:** Bevor sich DNS-Name oder Port ändern, muss die neue Adresse als Umleitungs-URI in der App-Registrierung der Plattform stehen. „Mit Microsoft anmelden und eintragen“ erledigt das mit einem Admin des Heim-Tenants (wie im Setup-Assistenten); die alten Adressen bleiben eingetragen. Die alte Adresse beantwortet Caddy auf Wunsch weiter (`YLM_DOMAIN_ALIASES`): Darüber erfahren verbundene Agents die neue Adresse und ziehen um, sobald sie dort ein gültiges Zertifikat vorfinden. Passkeys lokaler Konten gelten nur für den alten Namen; diese Konten melden sich dann mit Passwort + TOTP oder einem Notfallcode an und richten einen neuen Passkey ein.
- **Zertifikat per API tauschen** (z. B. wegen kürzerer Laufzeiten automatisch aus der Firmen-PKI): API-Schlüssel für alle Tenants mit dem Recht „HTTPS-Zertifikat tauschen“ (`certificate.write`), dann
  `curl -X PUT https://ylm.firma.de/api/v1/certificate -H "X-Api-Key: …" -H "Content-Type: application/json" -d '{"certificatePem":"…","keyPem":"…"}'`.
  `GET /api/v1/certificate` zeigt Art, Aussteller und Ablaufdatum. Jeder Tausch steht im Audit-Log (`platform.hosting_changed`, auch als Webhook).
- **Notfall:** Ist die Plattform nach einer Änderung nicht erreichbar, im Installationsordner `.env.bak` zurück nach `.env` kopieren und `docker compose up -d` ausführen.

### 1.11 Alte Installation aus einem Git-Checkout

Frühe Versionen wurden direkt im geklonten Repository installiert. Das wird nicht mehr empfohlen. Wer so installiert hat, kann dort bleiben: `git pull`, dann `docker compose up -d`. Damit kommen die Datensicherung und (bei Bedarf) Caddy dazu. Eigene Änderungen an `docker-compose.yml` vorher in `docker-compose.override.yml` bzw. `.env` verschieben (`git stash` hilft beim Aufräumen). Für einen Wechsel in einen eigenen Ordner wie oben: sichern, per Skript neu installieren, wiederherstellen (1.7, Schritte 1 bis 3; Adresse und Entra bleiben gleich).

### 1.12 Deinstallieren oder neu anfangen

```powershell
cd $HOME\YubikeyLifecycleManager          # bzw. /opt/ylm
docker compose exec backup sh /backup.sh now   # optional: letzte Sicherung, Archiv aus backups\ wegkopieren
docker compose --profile https down -v --remove-orphans
cd $HOME; Remove-Item -Recurse -Force .\YubikeyLifecycleManager   # unter Linux: sudo rm -rf /opt/ylm
```

`down -v` löscht Datenbank, App-Zertifikat und Schlüssel **unwiderruflich**. Danach:

- **Agent:** unter Windows-Einstellungen → Apps „Yubikey Lifecycle Manager Agent“ deinstallieren. Für eine Neuinstallation der Plattform kann er bleiben; er braucht dann nur einen neuen Kopplungscode.
- **Stammzertifikat** (nur Windows-Standardinstallation): `certlm.msc` → Vertrauenswürdige Stammzertifizierungsstellen → Zertifikat „Caddy Local Authority …“ löschen.
- **Entra:** Die App-Registrierung „Yubikey Lifecycle Manager …“ (mit dem Namen der Organisation) im Heim-Tenant unter App-Registrierungen löschen. In angebundenen Kunden-Tenants bleibt die Unternehmensanwendung stehen, bis ein Admin sie dort löscht.

Eine Neuinstallation fängt bei null an: Setup-Assistent, neue App-Registrierung, Tenants neu anbinden. Eine alte Sicherung lässt sich nach der Neuinstallation wie in [1.6](#16-datensicherung-und-wiederherstellung) einspielen; dann läuft die Plattform wieder mit der alten App-Registrierung und den alten Tenants (die neu angelegte App-Registrierung kann dann weg).

## 2. Einrichtung (einmalig)

1. `https://<adresse>/setup` öffnen und das Setup-Token aus dem Log eingeben.
2. Organisation und öffentliche Adresse eintragen.
3. **Bei Microsoft anmelden**: normale Microsoft-Anmeldung im Browser (wie `Connect-MgGraph`, Autorisierungscode mit PKCE) als Globaler Administrator des **Heim-Tenants** (alternativ Anwendungsadministrator plus Administrator für privilegierte Rollen/Privileged Role Administrator; Anwendungsadministrator allein reicht nicht, weil er die Admin-Zustimmung für die Graph-Anwendungsberechtigungen nicht erteilen darf). Bei Rollen per PIM die Rolle vorher aktivieren. Microsoft leitet danach auf `http://localhost` zurück: Läuft die Plattform auf demselben PC, geht es in der Regel automatisch weiter. Auf einem Server zeigt der Browser „Seite nicht erreichbar“; dann die komplette Adresse aus der Adresszeile (`http://localhost/?code=…`) in den Assistenten kopieren. Die Anmeldung mit Code (Device Code) gibt es nur noch als Ausweichweg, weil sie in vielen Tenants per Conditional Access gesperrt ist. Die Plattform erzeugt dann selbst das App-Zertifikat, legt die mandantenfähige App-Registrierung samt Dienstprinzipal an und erteilt den Admin-Consent. Scheitert der Abschluss der Anmeldung auf dem Server, zeigen Anmeldefenster und Assistent die Ursache; Details stehen in `docker compose logs server`. Die Anmeldung läuft über Microsofts App „Microsoft Graph Command Line Tools“, weil die Installation zu diesem Zeitpunkt noch keine eigene App hat; das Token bleibt nur im Arbeitsspeicher und wird nach dem Abschluss verworfen.
4. Im Abschluss den ersten Owner bestätigen (vorausgefüllt mit dem angemeldeten Konto) und wählen, ob der Heim-Tenant gleich als erster Tenant angebunden wird (Standard: ja).
5. Mit dem Konto des ersten Owners anmelden (mit YubiKey).

Ausweichweg, z. B. wenn Conditional Access die Code-Anmeldung sperrt: Im Assistenten „Alternativ: per PowerShell-Skript oder manuell anlegen“ aufklappen, das Skript als Globaler Administrator im Heim-Tenant ausführen (oder die App nach der Anleitung von Hand anlegen) und Client-ID und Tenant-ID eintragen.

Benötigte Anwendungsberechtigungen (Microsoft Graph): `UserAuthenticationMethod.ReadWrite.All`, `User.Read.All`, `GroupMember.Read.All`, `Policy.Read.All`, `Policy.ReadWrite.AuthenticationMethod`, `AuditLog.Read.All`, `Organization.Read.All`.

**Weniger Rechte (optional): nur Passkeys.** `UserAuthenticationMethod.ReadWrite.All` erlaubt der App, alle Anmeldemethoden der Benutzer zu ändern, also auch Telefonnummern, Authenticator-Einträge und befristete Zugriffspässe (TAP). Wer TAP und „Methoden entfernen“ auf der Rollout-Seite nicht braucht, setzt in der `.env` `YLM_GRAPH_PERMISSIONS=passkeys`. Die Plattform verlangt dann statt dieses Rechts `UserAuthMethod-Passkey.ReadWrite.All` (nur Passkeys anlegen, lesen, löschen) und `UserAuthenticationMethod.Read.All` (Methoden für die Rollout-Übersicht lesen). TAP und das Entfernen anderer Methoden sind dann in Oberfläche und API ausgeschaltet; Registrieren, Sperren und Löschen von Passkeys funktionieren wie gewohnt.

- Bei einer **neuen Installation** die Variable vor der Einrichtung setzen; der Assistent legt die App dann gleich mit den kleineren Rechten an.
- Bei einer **bestehenden Installation**: Variable setzen, `docker compose up -d` ausführen, dann im Entra Admin Center unter **App-Registrierungen → Yubikey Lifecycle Manager → API-Berechtigungen** die beiden neuen Anwendungsberechtigungen hinzufügen, `UserAuthenticationMethod.ReadWrite.All` entfernen und in jedem angebundenen Tenant den Admin-Consent erneut erteilen (Tenant-Übersicht → „Consent erneut erteilen“). Solange das alte Recht noch erteilt ist, meldet die Tenant-Prüfung keinen Fehler, weil es die neuen Rechte mit abdeckt.
- Zurück zu `full`: Variable entfernen oder auf `full` setzen und das alte Recht wieder hinzufügen und zustimmen.

### Neue Version veröffentlichen (Entwicklung)

Vorher in `web/src/changelog.md` einen Abschnitt für die neue Version ergänzen (daraus entstehen Versionsverlauf und Release-Notes). Dann auf GitHub unter **Actions → Release erstellen → Run workflow** (Branch `main`) starten. Der Workflow nimmt die oberste Version aus dem Changelog (oder die eingegebene), prüft, dass es den Tag noch nicht gibt und alle Checks für den aktuellen Stand von `main` grün sind, setzt den Tag und startet den Workflow `Release`. Ein Git-Checkout ist dafür nicht nötig. Von Hand geht es weiterhin mit `git tag v0.14.0 && git push origin v0.14.0`. Der Workflow `Release` baut das Agent-MSI, legt es ins Server-Image, veröffentlicht `ghcr.io/panpakapancake/yubikey-lifecycle-manager` und das Updater-Image auf GHCR und erstellt das GitHub-Release mit dem MSI. In einem Fork müssen die Pakete auf GHCR einmalig auf „Public“ gestellt werden, damit Installationen sie ohne Anmeldung laden können.

### Benutzer und Anmeldung

Unter **Partner → Benutzer & Rollen** gibt es drei Anmeldearten:

- **Entra-SSO:** Konten aus dem Heim-Tenant melden sich über Microsoft an, passwortlos mit YubiKey.
- **Lokales Konto (Passkey), empfohlen:** Für Kundenzugriffe oder Breakglass. Das Konto existiert nur auf der Plattform. Nach dem Anlegen zeigt die Oberfläche einen Einmal-Link, der drei Tage gilt. Darüber registriert die Person ihren YubiKey als Passkey. Weitere Schlüssel fügt sie unter „Mein Konto“ hinzu.
- **Lokales Konto (Passwort + TOTP):** Nur, wenn kein Passkey möglich ist. Anmeldung mit Passwort (mindestens 14 Zeichen) und TOTP-Code aus einer Authenticator-App, ebenfalls per Einmal-Link eingerichtet. Nach fünf Fehlversuchen ist das Konto 15 Minuten gesperrt. Ein neuer Link setzt Passwort und TOTP zurück.

Auf der Anmeldeseite erscheint „Mit Passkey anmelden“, sobald das erste lokale Konto einen Passkey eingerichtet hat, und „Lokales Konto mit Passwort und Code“, sobald das erste Konto mit Passwort + TOTP eingerichtet ist. Vorher sind die Wege ausgeblendet, weil sich darüber noch niemand anmelden kann.

**Notfallcodes:** Jeder Owner kann unter **Mein Konto → Notfallcodes** acht Einmal-Codes erzeugen und ausdrucken. Solange es keine gibt (oder nur noch zwei übrig sind), weist ein Hinweis oben auf jeder Seite darauf hin, auch direkt nach der ersten Anmeldung nach der Installation. Auf der Anmeldeseite meldet „Mit Notfallcode anmelden“ den Owner ohne Microsoft oder Passkey an. Jeder Code gilt einmal; gespeichert ist nur ein SHA-256-Hash. Neue Codes machen alle alten ungültig. Jede Nutzung steht als `auth.recovery_code_used` im Audit-Log und lässt sich unter **Benachrichtigungen** als Webhook oder Mail-Alarm („Anmeldung mit Notfallcode“) melden. Codes eines Kontos, das kein aktiver Owner mehr ist, funktionieren nicht.

Passkeys sind an die Server-Adresse gebunden (`Ylm__PublicBaseUrl` bzw. die Adresse aus der Einrichtung) und funktionieren nur über HTTPS (Ausnahme: `localhost`). Wird die Adresse später geändert, müssen lokale Benutzer ihre Passkeys neu einrichten.

Entra-SSO lässt sich unter **Globale Einstellungen → Anmeldung an der Plattform** abschalten, sobald ein aktiver Owner ein eingerichtetes lokales Konto hat.

## 3. Tenant anbinden

„Tenants“ → „Tenant hinzufügen“ → Anmeldung als Globaler Administrator des Kunden-Tenants → Admin-Consent. Danach prüft die Plattform die Passkey-(FIDO2-)Richtlinie und bietet „Jetzt beheben“ an. Zielgruppe (mehrere Einschluss- und Ausschlussgruppen) und Sync-Intervall stellen Sie auf der Tenant-Seite ein.

### Hierarchie und Vererbung

Einstellungen liegen auf drei Ebenen: **Plattform → Tenant → Gruppe**.

| Ebene | Was dort eingestellt wird |
|---|---|
| Plattform (Menü „Plattform“) | API-Schlüssel, globale Zusatzfelder, Profile für alle Tenants, Benutzer und Rollen |
| Tenant | Zielgruppe, FIDO2-Prüfung, Sync, eigene Profile und lokale Zusatzfelder; geerbte Zusatzfelder verändern (Bezeichnung, Pflicht, Optionen) oder deaktivieren |
| Gruppe | Profil pro Entra-Gruppe; der Registrierungs-Assistent schlägt es für Mitglieder vor (erste passende Zeile gewinnt) |

Die Tenant-Seite zeigt bei jedem Zusatzfeld, ob es global geerbt, im Tenant verändert, deaktiviert oder lokal angelegt ist. „Zurücksetzen“ stellt die Vererbung wieder her.

Beim Offboarding entfernt die Plattform ihre Daten nach der Aufbewahrungsfrist. Die Unternehmensanwendung im Kunden-Tenant muss ein Admin dort selbst löschen (Link in der Oberfläche).

## 4. Agent auf dem Admin-PC (Windows)

Der Agent greift auf den eingesteckten YubiKey zu (PIN, Registrierung, Seriennummer und Firmware auslesen). Er besteht aus einem Windows-Dienst und einer Tray-App und verbindet sich ausgehend mit der Plattform. Voraussetzung: Windows 10 oder 11 (x64) und ein Konto, das lokaler Administrator ist.

### 4.1 Installieren

1. MSI besorgen, am besten in der Weboberfläche unter **Mein Agent → Agent herunterladen**: Diese Version passt immer zum Server. Alternativ `YubikeyLifecycleManager-Agent.msi` von der [Release-Seite](https://github.com/PanPakaPancake/Yubikey-Lifecycle-Manager/releases/latest).
2. MSI per Doppelklick installieren und die UAC-Abfrage bestätigen. Ist das MSI noch nicht signiert (siehe unten), warnt SmartScreen: „Weitere Informationen“ → „Trotzdem ausführen“. Bei Problemen mit Protokoll installieren: `msiexec /i YubikeyLifecycleManager-Agent.msi /l*v "$env:TEMP\ylm-msi.log"`.

Das MSI richtet ein:

- den Dienst `YubikeyLifecycleManagerAgent` (LocalSystem, startet automatisch). Er braucht diese Rechte, weil Windows den direkten FIDO-Zugriff (PIN setzen, Reset) sonst sperrt.
- die Tray-App `YlmTray.exe` mit Autostart für alle Benutzer (`HKLM\…\Run`). Wer das Tray-Symbol nicht möchte, schaltet unter Tray → **Einstellungen** „Mit Windows starten“ für sich ab. Starten lässt sie sich dann weiterhin über das Startmenü.

Dateien liegen unter `C:\Program Files\Yubikey Lifecycle Manager\Agent\`, Einstellungen, Kopplung und Protokolle unter `C:\ProgramData\YubikeyLifecycleManager\Agent\`.

### 4.2 Koppeln

1. Weboberfläche → **Mein Agent** → **Kopplungscode erzeugen** (10 Minuten gültig, einmal verwendbar).
2. Rechtsklick auf das Tray-Symbol → **Koppeln …** → Server-Adresse und Code eingeben.

Die Server-Adresse ist genau die, die im Browser in der Adresszeile steht (sie steht auch unter „Plattform-Adresse“ auf der Seite **Mein Agent**):

| Installation | Adresse zum Koppeln |
|---|---|
| Windows-Standard (`install.ps1`) | `https://localhost` (ohne Port) |
| Server mit interner CA oder eigenem Zertifikat | z. B. `https://ylm.firma.local` |
| Hinter Reverse Proxy / ZTNA | die Adresse des Proxys (`YLM_PUBLIC_URL`) |
| Nur ohne HTTPS installiert (`-Mode local`) | `http://localhost:8080` |

Hinweise:

- Bei HTTPS muss der PC dem Zertifikat vertrauen, und zwar im **Computer**-Speicher, weil der Dienst als SYSTEM läuft. Bei der internen CA also das Stammzertifikat wie in [1.2](#12-server-im-internen-netz-empfohlen) verteilen. Die Windows-Standardinstallation erledigt das für den eigenen PC.
- Koppeln, Entkoppeln und das Ändern der automatischen Updates verlangen Administratorrechte: Windows fragt per UAC nach (Standardbenutzer geben dort die Anmeldedaten eines Administrators ein). Grund: Der Agent-Dienst installiert als SYSTEM Updates vom gekoppelten Server. Ohne diese Abfrage könnte Schadsoftware im Benutzerkonto den Agent unbemerkt an einen fremden Server hängen.
- Wird der Agent in der Weboberfläche entfernt oder die Plattform neu installiert, zeigt der Tray „Kopplung ungültig – neu koppeln“: einfach mit einem neuen Code neu koppeln.
- Das Agent-Token liegt in `agent.json`, mit DPAPI verschlüsselt (wo Windows das zulässt) und in einer Datei, die nur SYSTEM und Administratoren lesen dürfen.

### 4.3 Updates und Fehlersuche

Neue Versionen installiert der Agent selbst ([1.9](#19-updates)); von Hand geht es mit einem neueren MSI oder unter Tray → **Einstellungen** → „Jetzt nach Updates suchen“. Protokolle: Tray → **Logs öffnen** bzw. `C:\ProgramData\YubikeyLifecycleManager\Agent\logs`.

Signatur: Release-MSIs werden signiert, sobald die Signierung über SignPath eingerichtet ist ([SIGNIERUNG.md](SIGNIERUNG.md)). Ein signierter Agent installiert nur Updates vom selben Unterzeichner.

Für Tests ohne Key: `YlmAgent.exe --simulate` startet den Agent mit einem simulierten YubiKey. Selbst bauen (Windows, .NET 10 SDK): `pwsh installer/build.ps1`, Ergebnis in `installer\out\`.

## 5. API

API-Schlüssel legen Owner unter „Globale Einstellungen → API-Schlüssel“ an. Ein Schlüssel gilt für alle Tenants (auch künftig angebundene) oder nur für ausgewählte und hat eigene Rechte. Beides lässt sich später unter „Rechte ändern“ anpassen (Audit-Log `apikey.scope_changed` mit vorher/nachher). Aufruf mit Header `X-Api-Key: ylm_…`. Die Endpunkte liefern ohne Parameter alle Tenants des Schlüssels, mit `?tenant=` (Plattform-ID, Entra-Tenant-ID oder Standard-Domain) nur einen. Die OpenAPI-Beschreibung liegt unter `/openapi/v1.json`, die interaktive Dokumentation unter `/api/docs`; dort steht bei jedem Endpunkt das benötigte Recht.

| Recht | Art | Endpunkte |
|---|---|---|
| `inventory.read` | lesen | `GET /tenants`, `/keys`, `/keys/{id}`, `/users/{upn}/keys` |
| `assignments.read` | lesen | `GET /assignments` (wer hat welchen Key) |
| `reports.read` | lesen | `GET /summary` |
| `batches.read` | lesen | `GET /batches`, `/batches/{id}` (Stapel mit Personen und Stand) |
| `audit.read` | lesen | `GET /audit` (fortlaufend mit `after=<sequence>`; Einträge ohne Tenant nur bei Schlüsseln für alle Tenants) |
| `inventory.write` | schreiben | `PATCH /keys/{id}`: Tags, Zusatzfelder, Notiz |
| `batches.write` | schreiben | `POST /batches`, `DELETE /batches/{id}`, `DELETE /batches/{id}/people/{personId}` |
| `keys.lock` | schreiben | `POST /keys/{id}/lock`: sperren, entfernt die Passkeys in Entra |

`GET /api/v1/me` braucht kein Recht und zeigt Name, Tenants und Rechte des Schlüssels. Fehlt ein Recht, antwortet die API mit `403` und nennt es. Vorlagen in der Oberfläche: „Nur lesen“, „Lesen + Stapel anlegen“, „Lesen + Schreiben“; jedes Recht lässt sich einzeln an- und abwählen. „Keys sperren“ gehört zu keiner Vorlage und wird immer einzeln gesetzt. Wer z. B. für alle Tenants lesen, aber nur in einem schreiben will, legt zwei Schlüssel an.

Bewusst nicht über die API: Keys zurücksetzen, ausmustern oder löschen, Anmeldemethoden entfernen, TAP erzeugen. Alle Änderungen über die API stehen im Audit-Log mit dem Schlüssel als Akteur (`api:<Name>`).

**Stapel aus dem Ticketsystem anlegen** (z. B. neue Mitarbeitende, die einen Key bekommen sollen):

```bash
curl -X POST https://<plattform>/api/v1/batches -H "X-Api-Key: ylm_…" -H "Content-Type: application/json" -d '{
  "tenant": "contoso.com", "ticketId": "INC-4711", "ticketUrl": "https://tickets.example/INC-4711",
  "note": "Neue Mitarbeitende", "dueDate": "2027-01-04", "profile": "Standard",
  "people": [ { "userPrincipalName": "anna@contoso.com" }, { "userPrincipalName": "ben@contoso.com", "serialNumber": 31234567 } ] }'
```

Ergebnis ist ein Stapel unter **Registrieren → Stapel** (Reiter „Anfragen“), den ein Admin am Agent Key für Key abarbeitet. `profile` ist das Standardprofil des Stapels (ohne Angabe das Standardprofil des Tenants); je Person gehen `profile` und `serialNumber` (fester Key). Gibt es zur selben `ticketId` schon einen offenen Stapel, kommen neue Personen dort dazu (`200` statt `201`), Personen, die schon drinstehen, werden nicht doppelt eingetragen. Unbekannte Personen: `422` mit `details.missing`. Bekommt eine Person ihren Key auf anderem Weg (Einzel-Wizard, geteilter Key), ist sie im Stapel automatisch erledigt. Den Stand liest das Ticketsystem mit `GET /api/v1/batches/{id}` oder `GET /api/v1/batches?ticketId=INC-4711`; Status je Person: `Pending`, `Running`, `Done` (mit `keySerialNumber`), `Failed`, `Skipped`. Zurückziehen: `DELETE /api/v1/batches/{id}/people/{personId}?reason=…` für eine Person, `DELETE /api/v1/batches/{id}?reason=…` für den ganzen Stapel.

**Frühere ToDo-API (bis 0.14.2, veraltet):** `GET/POST /api/v1/todos`, `GET/DELETE /api/v1/todos/{id}` funktionieren weiter, arbeiten aber auf Stapeln: Jedes ToDo ist eine Person in einem Stapel (die ToDo-ID ist die ID der Person, `batchId` der Stapel). Die Antworten tragen den Header `Deprecation: true`, in der OpenAPI-Beschreibung sind die Endpunkte als `deprecated` markiert. Bitte auf `/api/v1/batches` umstellen; die alten Endpunkte entfallen in einer späteren Version. Beim Update auf 0.14.3 wird jedes offene ToDo ein eigener Stapel (gleiche ID), erledigte und zurückgezogene ToDos stehen weiter im Audit-Log. Die Rechte `todos.read`/`todos.write` heißen jetzt `batches.read`/`batches.write` und werden beim Update umgestellt; Skripte, die Schlüssel noch mit den alten Namen anlegen, funktionieren weiter.

Schlüssel aus Versionen vor 0.9.2 behalten beim Update genau ihre bisherigen Rechte: alles Lesende außer dem Audit-Log, dazu `batches.write` (früher `todos.write`), wenn „ToDo-Liste schreiben“ angehakt war.

## 5a. Benachrichtigungen

Unter „Benachrichtigungen“ (Partnerebene, Recht „API und Integrationen“) legt man pro Empfänger fest, welche Ereignisse gemeldet werden (alle oder nur ausgewählte, alle oder ausgewählte Tenants):

- **Webhooks**: JSON per `POST` bei ausgewählten Ereignissen, signiert mit `X-YLM-Signature: sha256=HMAC-SHA256(Geheimnis, X-YLM-Timestamp + "." + Body)`. Fehlschläge werden bis zu fünfmal wiederholt (1 min bis 6 h). Der Server braucht ausgehenden Zugriff auf die Ziel-URLs.
- **Mail-Alarme**: sofortige Mail an feste Empfänger bei ausgewählten Ereignissen, über den SMTP-Server der Mail-Berichte. Gleiche Warteschlange und Wiederholungen wie bei Webhooks.
- **Mail-Berichte**: SMTP-Server eintragen (Passwort wird verschlüsselt gespeichert), dann Berichte täglich, wöchentlich oder monatlich mit Dashboard-PDF und optional Keys-CSV.
- **NinjaRMM**: keine eigene Anbindung; Ereignisse gehen über einen Webhook an NinjaOne bzw. an ein Zwischensystem, das sie dort verarbeitet.

Für Ticketsysteme interessant sind die Ereignisse zu Anfragen (Stapel aus Ticketsystem oder Erinnerung), jeweils mit `ticketId` und `ticketUrl` in `details`: `batch.request_created` (Personen eingetragen), `batch.request_completed` (eine Person hat ihren Key, mit `serialNumber`), `batch.request_cancelled` (Person zurückgezogen oder übersprungen). Bis 0.14.2 hießen sie `todo.created`, `todo.completed` und `todo.cancelled`; bestehende Abos werden beim Update umgestellt.

**Audit-Log-Anker:** Das Audit-Log ist eine Hash-Kette; „Integrität prüfen“ erkennt jede Änderung an einzelnen Einträgen. Wer direkten Zugriff auf die Datenbank hat, könnte die Kette aber komplett neu berechnen. Dagegen hält die Plattform einmal täglich (`Ylm__AuditAnchorHours`, Standard 24, `0` = aus) Nummer und Hash des letzten Eintrags als Ereignis `audit.anchor` („Audit-Log-Anker“, Gruppe „Sicherheit“) fest, wenn seit dem letzten Anker etwas dazukam. Abonniert man es per Webhook (z. B. an ein SIEM) oder Mail-Alarm an ein Postfach außerhalb der Plattform, liegt der Prüfwert dort, wo ein Angreifer mit Datenbankzugriff nicht hinkommt. Zur Prüfung im Audit-Log unter „Mit einem Anker von außen prüfen“ `details.sequence` und `details.hash` eines aufbewahrten Ankers eintragen (oder `GET /api/audit/verify?anchorSequence=…&anchorHash=…`): Passt der Hash nicht mehr, wurde das Log nachträglich umgeschrieben. Der Anker steht zusätzlich im Server-Protokoll (`Audit-Log-Anker:`), das sich ebenfalls an ein zentrales Logsystem schicken lässt.

## 6. Entwicklung

```bash
# Backend (PostgreSQL lokal, Benutzer/Passwort ylm/ylm)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Ylm.Server
# Web-Oberfläche mit Hot Reload (Proxy auf :5080)
cd web && npm ci && npm run dev
# Tests (legt je Test eine Datenbank ylm_test_* an)
dotnet test
```

Im Development-Modus gibt es auf der Login-Seite eine Entwicklungs-Anmeldung ohne Entra (`AuthMode=Development`).

Den kompletten Stapel aus dem Quellcode bauen (statt die Release-Images zu laden):

```bash
cp .env.example .env
docker compose -f docker-compose.yml -f docker-compose.build.yml up -d --build
# zurück zu den Release-Images
docker compose pull && docker compose up -d
```
