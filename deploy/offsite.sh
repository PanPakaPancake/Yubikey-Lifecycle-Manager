#!/bin/sh
# Kopiert die Sicherungen aus ./backups zusätzlich an ein externes Ziel (S3, Azure Blob, SMB-Freigabe, SFTP,
# WebDAV/Nextcloud, OneDrive …). Läuft im Compose-Dienst "backup-offsite" (Image rclone/rclone).
#
#   sh /offsite.sh            Dienst: kopiert alle BACKUP_OFFSITE_INTERVAL Minuten neue Sicherungen
#   sh /offsite.sh now        sofort kopieren
#   sh /offsite.sh list       Sicherungen am Ziel anzeigen
#
# Einstellungen in .env:
#   BACKUP_REMOTE             Ziel im rclone-Format NAME:PFAD, z. B. s3:firma-backups/ylm (leer = aus)
#   BACKUP_REMOTE_KEEP_DAYS   Sicherungen am Ziel nach so vielen Tagen löschen (Standard 0 = nie, das Ziel
#                             regelt die Aufbewahrung, z. B. per Lifecycle-Regel oder Object Lock)
#   BACKUP_OFFSITE_INTERVAL   Minuten zwischen zwei Läufen (Standard 60)
# Das Ziel NAME richtet man einmalig ein (landet in ./rclone/rclone.conf):
#   docker compose run --rm backup-offsite config
# Kopiert werden nur fertige Sicherungen (ylm-*.tar.gz bzw. .tar.gz.enc). Am Ziel wird nie etwas überschrieben,
# und ohne BACKUP_REMOTE_KEEP_DAYS auch nichts gelöscht. Sicherungen am besten verschlüsselt anlegen (BACKUP_PASSPHRASE).
set -eu

REMOTE="${BACKUP_REMOTE:-}"
KEEP_DAYS="${BACKUP_REMOTE_KEEP_DAYS:-0}"
INTERVAL="${BACKUP_OFFSITE_INTERVAL:-60}"

log() { echo "$(date '+%Y-%m-%d %H:%M:%S') $*"; }

# rclone mit Protokoll in eine Datei; bei Fehler die letzten Zeilen zeigen, sonst nur kopierte/gelöschte Dateien.
rc() {
	out=$(mktemp)
	if rclone "$@" -v >"$out" 2>&1; then
		sed -n -e 's/.*INFO  : \(ylm-[^:]*\): Copied.*/Kopiert: \1/p' -e 's/.*INFO  : \(ylm-[^:]*\): Deleted.*/Am Ziel entfernt: \1/p' "$out"
		rm -f "$out"
	else
		tail -n 5 "$out"; rm -f "$out"; return 1
	fi
}

copy() {
	if [ "$KEEP_DAYS" -gt 0 ] 2>/dev/null; then age="--max-age ${KEEP_DAYS}d"; else age=""; fi
	# Ältere Sicherungen als die Aufbewahrung am Ziel nicht erneut hochladen.
	# shellcheck disable=SC2086
	rc copy /backups "$REMOTE" --include 'ylm-*.tar.gz' --include 'ylm-*.tar.gz.enc' --ignore-existing --immutable $age
	if [ -n "$age" ]; then
		rc delete "$REMOTE" --include 'ylm-*.tar.gz' --include 'ylm-*.tar.gz.enc' --min-age "${KEEP_DAYS}d"
	fi
	log "Abgleich mit $REMOTE abgeschlossen."
}

case "${1:-serve}" in
	now|list)
		[ -n "$REMOTE" ] || { log "BACKUP_REMOTE ist nicht gesetzt (docs/BETRIEB.md, Datensicherung extern)."; exit 1; }
		if [ "$1" = now ]; then copy; else rclone lsl "$REMOTE" --include 'ylm-*'; fi
		;;
	serve)
		if [ -z "$REMOTE" ]; then
			log "Externe Kopie der Sicherungen ist aus (BACKUP_REMOTE leer)."
			exec sleep infinity
		fi
		case "$INTERVAL" in ''|*[!0-9]*) log "BACKUP_OFFSITE_INTERVAL muss eine Zahl (Minuten) sein."; exit 1 ;; esac
		[ "$INTERVAL" -ge 5 ] || INTERVAL=5
		log "Kopiere Sicherungen alle $INTERVAL Minuten nach $REMOTE."
		while true; do
			( copy ) || log "Kopieren nach $REMOTE fehlgeschlagen. Ziel und ./rclone/rclone.conf prüfen: docker compose run --rm backup-offsite lsd ${REMOTE%%:*}:"
			sleep $((INTERVAL * 60))
		done
		;;
	*) exec rclone "$@" ;;
esac
