# Entra-Berechtigungen und Datenschutz

[English](en/PERMISSIONS-PRIVACY.md) · **Deutsch**

Diese Seite beantwortet die ersten Fragen von Kunden, Sicherheits- und Datenschutzbeauftragten: Welche Rechte bekommt die Plattform in Microsoft Entra, wofür braucht sie sie, und welche personenbezogenen Daten speichert sie wo und wie lange. Sie hilft beim Verzeichnis der Verarbeitungstätigkeiten (Art. 30 DSGVO) und bei der Freigabe der App im Tenant. Rechtsberatung ist sie nicht.

## Wer verarbeitet was

Die Plattform ist **selbst gehostet**. Es gibt keinen Dienst des Projekts, an den Daten gehen. Verantwortlich ist, wer sie betreibt (bei einem IT-Dienstleister in der Regel als Auftragsverarbeiter seiner Kunden). Alle Daten liegen in der PostgreSQL-Datenbank und im Volume `data` auf dem eigenen Server sowie in den Sicherungen.

Verbindungen nach außen baut nur der Server auf, und nur zu Zielen, die der Betreiber festlegt: Microsoft Entra / Graph der angebundenen Tenants, eigener Mail-Server, eingerichtete Webhooks, Ticketsysteme über die API, optional ein externes Sicherungsziel. Dazu einmal täglich die GitHub-API auf neue Versionen (abschaltbar mit `Ylm__UpdateCheckEnabled=false`) und beim Update `ghcr.io`/Sigstore. Der Agent spricht nur mit dem Server, mit dem er gekoppelt ist.

## Berechtigungen in Entra

Die Plattform legt bei der Einrichtung im **Heim-Tenant** eine eigene, mandantenfähige App-Registrierung an. Kunden-Tenants stimmen dieser App beim Anbinden per Admin-Consent zu. Die App meldet sich mit einem Zertifikat an (kein Geheimnis), das nur auf dem eigenen Server liegt.

### Anwendungsberechtigungen (Microsoft Graph)

| Berechtigung | Wofür |
|---|---|
| `UserAuthenticationMethod.ReadWrite.All` | Kern der Plattform: Passkey (FIDO2) im Namen einer Person registrieren (`fido2Methods/creationOptions`, `POST fido2Methods`), registrierte Methoden lesen (Inventar, Sync, Rollout-Übersicht), auf Wunsch alte Methoden entfernen und befristete Zugriffspässe (TAP) erzeugen |
| `User.Read.All` | Personen suchen und anzeigen (Name, UPN, Mail, Abteilung, Konto aktiv), Ausscheider erkennen |
| `GroupMember.Read.All` | Zielgruppen des Tenants, Stapel aus einer Gruppe, Profil je Gruppe, geschützte Gruppen |
| `Policy.Read.All` | Passkey-(FIDO2-) und TAP-Richtlinie prüfen (Tenant-Prüfungen) |
| `Policy.ReadWrite.AuthenticationMethod` | „Jetzt beheben“: fehlende Einstellungen der FIDO2- bzw. TAP-Richtlinie setzen |
| `AuditLog.Read.All` | Bericht „registrierte Methoden“ (`userRegistrationDetails`) für Rollout-Übersicht und Schutz von Admin-Konten, letzte Anmeldung (`signInActivity`) für die Erinnerung „Keys lange nicht benutzt“ |
| `Organization.Read.All` | Name und Domänen des Tenants anzeigen, Tenant eindeutig zuordnen |

`UserAuthenticationMethod.ReadWrite.All` ist das stärkste Recht: Wer die Plattform übernimmt, könnte in jedem angebundenen Tenant Anmeldemethoden ändern. Darum gehören die Plattform nicht offen ins Internet, Admins melden sich phishing-resistent an, kritische Aktionen verlangen eine frische Bestätigung, und alle Änderungen stehen im Audit-Log. Wer TAP und „Methoden entfernen“ nicht braucht, setzt `YLM_GRAPH_PERMISSIONS=passkeys`: Dann verlangt die Plattform statt dieses Rechts nur `UserAuthMethod-Passkey.ReadWrite.All` (Passkeys anlegen, lesen, löschen) und `UserAuthenticationMethod.Read.All` (Methoden lesen) und kann Passwörter, Telefonnummern oder Authenticator-Einträge nicht mehr ändern ([BETRIEB.md](BETRIEB.md), Einrichtung).

### Delegierte Berechtigungen

| Wo | Berechtigung | Wofür |
|---|---|---|
| Anmeldung der Admins an der Plattform | `openid`, `profile`, `email`, `User.Read` | Single Sign-on mit Entra; die Plattform liest nur Name, UPN und Objekt-ID des angemeldeten Admins |
| Einmalig bei der Einrichtung (App „Microsoft Graph Command Line Tools“) | `Application.ReadWrite.All`, `AppRoleAssignment.ReadWrite.All`, `DelegatedPermissionGrant.ReadWrite.All` | App-Registrierung, Dienstprinzipal und Admin-Consent anlegen. Das Token bleibt nur im Arbeitsspeicher und wird nach der Einrichtung verworfen. Alternative: PowerShell-Skript oder manuelle Anlage |

Die Plattform liest **keine** Mails, Dateien, Kalender oder Anmeldeprotokolle einzelner Anmeldungen.

## Welche personenbezogenen Daten gespeichert werden

| Daten | Von wem | Zweck | Wo |
|---|---|---|---|
| Entra-Objekt-ID, UPN, Anzeigename, Mail, Abteilung, Konto aktiv | Personen mit Key oder in Stapeln/Anfragen | Zuordnung Key ↔ Person, Inventar, Berichte | Datenbank |
| Key-Daten: Seriennummer, Modell, Firmware, Passkey-ID und AAGUID, Registrierungsdatum, wer registriert hat, letzte Nutzung | Keys und ihre Inhaber | Lebenszyklus, Sicherheitshinweise, Nachweis | Datenbank |
| Verwahrer, Notizen, eigene Zusatzfelder und Tags | wie vom Betreiber eingegeben | wie vom Betreiber festgelegt | Datenbank |
| Plattform-Benutzer: UPN, Name, Rolle, Tenant-Zuständigkeit, Passkey-Daten (öffentlicher Schlüssel), Hash von Notfallcodes, verschlüsseltes TOTP-Geheimnis | Admins, Helpdesk, Prüfer | Anmeldung und Rechte | Datenbank, Schlüssel im Volume `data` |
| Audit-Log: Zeit, handelnde Person, Aktion, Ziel (z. B. UPN), Details, IP-Adresse | alle Aktionen | Nachvollziehbarkeit, Manipulationsschutz | Datenbank (Hash-Kette) |
| Agents: Name des PCs, gekoppelte Person, Version, letzter Kontakt | Admin-PCs | Verbindung und Updates | Datenbank |
| PIN-Briefe | Personen bei der Registrierung | Übergabe der ersten PIN | **nur im Arbeitsspeicher**, 30 Minuten (Stapel 4 Stunden), nie in der Datenbank |
| Profilbild | angemeldete Admins (Entra-SSO) | Anzeige oben rechts | nicht gespeichert, von Graph geladen und nur im Arbeitsspeicher zwischengespeichert |

PINs werden nicht gespeichert. Passkeys verlassen den YubiKey nicht; die Plattform kennt nur den öffentlichen Teil, den auch Entra kennt.

## Speicherdauer

| Was | Wie lange |
|---|---|
| Daten eines Tenants nach dem Offboarding | 30 Tage (`Ylm__OffboardingRetentionDays`), dann gelöscht; das Audit-Log behält den Vermerk |
| Registrierungen, die in Entra entfernt wurden | bleiben als Verlauf am Key (mit Datum und Grund), bis der Key gelöscht oder der Tenant offboarded wird |
| Audit-Log | unbegrenzt, nur anhängend (Voraussetzung für die Hash-Kette). Wer eine Frist braucht, exportiert und archiviert es extern; eine Löschfunktion gibt es bewusst nicht |
| Webhook-Zustellungen | mit Inhalt des Ereignisses in der Datenbank, zur Fehlersuche |
| Sicherungen | 14 Tage (`BACKUP_KEEP_DAYS`), verschlüsselt; Kopien am externen Ziel nach dessen Regeln |
| Server-Protokolle | Docker-Standard (`docker compose logs`), ohne PINs und Tokens |

Auskunft und Löschung einzelner Personen: Inventar und Audit-Log lassen sich nach UPN durchsuchen und exportieren. Keys einer ausgeschiedenen Person werden zurückgesetzt, ausgemustert oder gelöscht; Einträge im Audit-Log bleiben (berechtigtes Interesse an der Nachvollziehbarkeit, Art. 17 Abs. 3 DSGVO). Das sollte im Verzeichnis der Verarbeitungstätigkeiten so festgehalten sein.

## Technische und organisatorische Maßnahmen (Auszug)

- Betrieb im internen Netz oder hinter ZTNA, HTTPS überall, Sicherheits-Header und Content-Security-Policy.
- Anmeldung der Admins per Entra (Conditional Access des Betreibers) oder lokaler Passkey; Rechte je Rolle und Tenant; erneute Bestätigung vor kritischen Aktionen; Ratenbegrenzung der Anmeldung.
- App-Zertifikat und Geheimnisse mit ASP.NET Data Protection verschlüsselt; Sicherungen mit AES-256 und Passphrase.
- Audit-Log als Hash-Kette, täglicher Anker nach außen (Webhook/Mail), Integritätsprüfung in der Oberfläche.
- Signierte Container-Images und Agent-Updates; Updates mit Sicherung und automatischem Rollback.

Details: [Betrieb](BETRIEB.md), [Sicherheitsrichtlinie](../SECURITY.md).
