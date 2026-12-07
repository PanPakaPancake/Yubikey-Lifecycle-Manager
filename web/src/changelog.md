# Versionsverlauf

<!--
Pflege: Für jede Version einen Abschnitt "## <Version> · <Datum>" mit kurzen Stichpunkten in Alltagssprache.
Die App zeigt diese Datei unter "Versionsverlauf" an, der Release-Build übernimmt den Abschnitt der getaggten
Version als Beschreibung des GitHub-Releases (und damit als "Was ist neu" beim Update-Hinweis).
Optional vor dem Stichpunkt: "Neu:", "Verbessert:", "Behoben:" oder "Sicherheit:".
-->

## 0.14.5 · 2026-12-08
- Neu: Beim Registrieren lässt sich der Key optional mit einer selbst festgelegten PIN bereitstellen, statt mit der PIN aus dem Profil. Der Haken „Key mit einer festgelegten PIN bereitstellen“ ist standardmäßig aus; die PIN wird zweimal eingegeben und wie jede PIN geprüft (Mindestlänge des Keys, keine Wiederholungen oder Zahlenfolgen). Das geht im Einzel-Wizard, beim geteilten Key (wenn eine neue PIN gesetzt wird) und im Stapel, dort mit einer PIN für alle Keys des Durchlaufs. Der erzwungene PIN-Wechsel aus dem Profil und der PIN-Brief bleiben wie gewohnt. Die PIN wird weder gespeichert noch protokolliert; das Audit-Log vermerkt nur, dass sie vom Admin festgelegt wurde.
- Verbessert: Der Knopf „Sperren“ am Key entfällt, gesperrt wird jetzt immer über „Verloren oder defekt …“. Der Assistent steht dafür auch bei geteilten und Breakglass-Keys bereit (dort mit Vier-Augen-Freigabe, falls eingeschaltet) und kennt zusätzlich den Grund „Sonstiges“. Unter der Auswahl Verloren, Defekt, Gestohlen und Sonstiges steht jetzt, was der Grund bedeutet und was danach zu tun ist; bei „Defekt“ ist Ausmustern nicht mehr vorausgewählt. Ausmustern und TAP sind wie bisher abwählbar, so bleibt auch ein reines Sperren möglich. Über die API (`POST /keys/{id}/lock`) lässt sich weiterhin direkt sperren.

## 0.14.4 · 2026-12-05
- Neu: „Verloren oder defekt …“ am persönlichen Key: Ein Assistent sperrt den Key (Passkeys in Entra weg), mustert ihn auf Wunsch gleich aus, erzeugt auf Wunsch einen befristeten Zugriffspass (TAP) für die Person und führt danach direkt zur Registrierung des Ersatz-Keys.
- Neu: Bestandsbestätigung für geteilte und Breakglass-Keys. Am Key unter „Bestätigen …“ einen Link erzeugen (oder per Mail schicken); der Verwahrer bestätigt ohne Anmeldung, dass der Key noch da ist, oder meldet ihn als fehlend. Ein Admin kann auch selbst bestätigen. Neue Erinnerung „Bestandsbestätigung fällig“ (pro Tenant, z. B. alle 90 Tage) und neue Ereignisse für Webhooks und Mail-Alarme.
- Neu: Die Rollout Übersicht speichert einmal am Tag den Stand je Tenant und zeigt den Verlauf (Anteil mit Passkey) als Diagramm oder Tabelle. Unter „Exportieren“ gibt es dazu einen PDF-Nachweis mit aktuellem Stand und Verlauf, z. B. für Audits.
- Verbessert: Neue Reihenfolge im Kundenmenü: Übersicht, Rollout Übersicht, Inventar, Registrieren, Tenant-Einstellungen, Sicherheitshinweise, Audit-Log. „Freigaben“ (nur mit Vier-Augen-Freigabe) und „Erinnerungen“ (nur wenn ein Tenant sie nutzt) stehen zwischen „Registrieren“ und „Tenant-Einstellungen“.
- Behoben: Auf der Übersicht sitzt der animierte YubiKey samt Leuchten jetzt vollständig und mittig im rechten Bereich der Begrüßungskachel, statt unten rechts abgeschnitten zu sein oder die Abkürzungen zu überdecken. Ist die Kachel zu schmal, wird der Key ausgeblendet. Auch die Symbole in den Kennzahl-Kacheln (Keys aktiv, Im Lager, Sicherheitshinweise) stehen jetzt ganz in der Kachel.
- Sicherheit: Die Schlüssel, mit denen die Plattform Anmelde-Cookies und gespeicherte Geheimnisse schützt, liegen im Datenordner jetzt verschlüsselt. Den Schlüssel dafür (`YLM_DATA_PROTECTION_KEY`) legt das Installationsskript in der `.env` an; bestehende Installationen bekommen ihn, wenn das Installationsskript einmal erneut läuft. Vorhandene Schlüssel werden beim Start umgestellt. Verschlüsselte Sicherungen enthalten den Schlüssel, damit eine Wiederherstellung auf einem neuen Server klappt. Den Stand zeigt Plattform → Schlüsselschutz.
- Neu: Wahlweise kleinere Graph-Rechte. Mit `YLM_GRAPH_PERMISSIONS=passkeys` braucht die App statt `UserAuthenticationMethod.ReadWrite.All` nur `UserAuthMethod-Passkey.ReadWrite.All` und `UserAuthenticationMethod.Read.All`. TAP und „Methoden entfernen“ sind dann ausgeschaltet. Anleitung in docs/BETRIEB.md.
- Verbessert: Die Oberfläche lädt schneller: Seiten werden erst beim Aufruf geladen, die englischen Texte nur bei englischer Sprache. Der Start lädt rund 300 kB statt 1 MB.
- Verbessert: Auf React 19, Vite 8 und TypeScript 6 aktualisiert.
- Verbessert: Bessere Bedienbarkeit mit Screenreader: Reiter (Stapel, Benachrichtigungen, Passkeys erklärt) sind als Reiter erkennbar, Bausteine im PIN-Brief-Editor haben passende Namen. Jede Hauptseite wird jetzt automatisch auf Barrierefreiheit geprüft.
- Sicherheit: Der Agent lädt Windows-Bibliotheken nur noch aus dem Systemordner (Schutz vor untergeschobenen DLLs).
- Neu: Vor jedem Update per Klick legt die Plattform eine Sicherung an. Startet die neue Version nicht sauber (z. B. weil eine Datenbank-Umstellung scheitert), stellt sie automatisch die vorige Version und die Daten von vor dem Update wieder her. Das Protokoll zeigt jeden Schritt; abschaltbar mit `YLM_UPDATE_BACKUP=off`. Greift ab dem übernächsten Update, weil der Updater selbst erst mit diesem Update neu kommt.
- Neu: Sicherungen lassen sich automatisch an ein externes Ziel kopieren, z. B. S3, Azure Blob Storage, eine SMB-Freigabe, SFTP oder Nextcloud (neuer Dienst `backup-offsite` mit rclone, Einstellung `BACKUP_REMOTE`). Bestehende Installationen bekommen ihn mit dem erneuten Lauf des Installationsskripts.
- Neu: `/healthz` prüft jetzt auch die Datenbank und nennt die Version (503, wenn die Datenbank fehlt). Für Prometheus und andere Monitoring-Werkzeuge gibt es `/metrics` mit Kennzahlen zu Agents, Tenants, Entra-Sync, Keys und Webhook-Zustellungen, eingeschaltet per `YLM_METRICS_TOKEN`.
- Sicherheit: Kritische Aktionen verlangen eine frische Anmeldung. Liegt die Anmeldung länger als 15 Minuten zurück, fragt die Plattform vor dem Anlegen oder Ändern von Benutzern, Rollen und API-Schlüsseln, beim Anmeldeverfahren, bei Benachrichtigungszielen, Hosting, App-Zertifikat und Tenant-Offboarding noch einmal nach Passkey, Microsoft-Anmeldung bzw. Passwort und TOTP. Eine offen gelassene oder gestohlene Sitzung reicht dafür nicht mehr.
- Sicherheit: Agents, die sich 90 Tage nicht gemeldet haben (z. B. ausgemusterte Admin-PCs), werden automatisch entkoppelt; der Eintrag steht im Audit-Log. Bei Bedarf einfach neu koppeln.
- Sicherheit: Jeder Endpunkt der Plattform verlangt jetzt standardmäßig eine Anmeldung; öffentliche Endpunkte sind ausdrücklich freigegeben und werden automatisch geprüft.
- Sicherheit: Update auf Fido2 4.3.3 (zusätzliche Prüfungen bei der Passkey-Anmeldung) sowie neuere Versionen von Npgsql und Yubico-SDK.
- Verbessert: Die Registrierung im Auftrag nutzt jetzt die stabile Schnittstelle von Microsoft Graph (v1.0) statt der Beta-Version. Wo eine Microsoft-Cloud v1.0 noch nicht anbietet, weicht die Plattform automatisch auf beta aus.
- Behoben: Ein Update oder die Sicherheitsupdates der Container konnten PIN-Briefe löschen, die noch niemand heruntergeladen hatte (PINs werden nie gespeichert, die Keys mussten dann zurückgesetzt werden). Solange Registrierungen laufen oder PIN-Briefe offen sind, fragt die Plattform jetzt nach und startet erst nach Bestätigung neu. Die nächtlichen Sicherheitsupdates warten in diesem Fall bis zu 4 Stunden.
- Sicherheit: Einmal täglich hält die Plattform einen Prüfwert des Audit-Logs fest (Ereignis „Audit-Log-Anker“ für Webhooks und Mail-Alarme). Wer ihn außerhalb aufbewahrt, kann im Audit-Log unter „Mit einem Anker von außen prüfen“ feststellen, ob das Log nachträglich umgeschrieben wurde, selbst von jemandem mit Datenbankzugriff.
- Sicherheit: Die Container-Images werden ab dieser Version mit cosign signiert und tragen eine Paketliste (SBOM) und einen Herkunftsnachweis. Der Updater prüft die Signatur vor dem Update und protokolliert das Ergebnis; mit `YLM_UPDATE_VERIFY=require` verweigert er unsignierte Images.

## 0.14.3 · 2026-12-01
- Neu: Nacherfassen geht jetzt auch von Hand, ohne Agent und ohne den Key am PC (Nacherfassen → „Manuell eintragen“). Seriennummer und Firmware kommen z. B. aus Yubico Authenticator beim Nutzer, das Modell ist mit dem Wert aus Entra vorbelegt. Der Weg per Agent bleibt der empfohlene.
- Neu: Von Hand nacherfasste Keys tragen im Inventar und in der Key-Ansicht den Hinweis „manuell erfasst“, weil die Angaben nicht vom Key bestätigt sind. Sicherheitshinweise richten sich nach der eingetragenen Firmware. Über „Per Agent bestätigen“ lässt sich der Key später einstecken; die ausgelesenen Werte ersetzen dann die Handeingabe.
- Sicherheit: Die Handeingabe wird geprüft: Seriennummer mit höchstens 8 Stellen, Firmware im Format 5.7.1, eine Seriennummer gibt es nur einmal (auch tenantübergreifend). Liegt der Key schon im Lager, muss die Firmware zu den dort ausgelesenen Angaben passen. Jede manuelle Erfassung steht im Audit-Log (`key.identified` mit `manual: true`).
- Verbessert: Im Kundenmenü stehen „Sicherheitshinweise“ und „Erinnerungen“ jetzt ganz unten, nach dem Audit-Log.
- Neu: Die ToDo-Liste ist in der Stapelregistrierung aufgegangen. Meldet ein Ticketsystem Personen, die einen Key bekommen sollen, entsteht daraus direkt ein Stapel mit Ticket-Nummer, Link und Fälligkeit, der sich am Agent Key für Key abarbeiten lässt. Solche Anfragen stehen unter Registrieren → Stapel im Reiter „Anfragen“; der Menüpunkt „ToDo-Liste“ entfällt, alte Lesezeichen führen dorthin.
- Neu: Schnittstelle `POST /api/v1/batches` für Ticketsysteme: ein Stapel je Ticket mit beliebig vielen Personen, optional mit Profil und fester Seriennummer je Person. Gleiches Ticket noch einmal geschickt ergänzt den offenen Stapel statt einen zweiten anzulegen. Dazu `GET /api/v1/batches` (Stand je Person) sowie Zurückziehen einzelner Personen oder des ganzen Stapels.
- Verbessert: Bekommt eine Person aus einer Anfrage ihren Key auf anderem Weg (Einzel-Wizard, geteilter Key), ist sie im Stapel automatisch erledigt – wie bisher beim ToDo.
- Verbessert: Die Erinnerung „Personen ohne Ersatz-Key“ trägt die Betroffenen auf Wunsch in einen gemeinsamen Stapel „Ersatz-Keys (Erinnerung)“ ein statt einzelne ToDos anzulegen.
- Hinweis für Ticketsystem-Anbindungen: Die bisherige ToDo-Schnittstelle (`/api/v1/todos`) funktioniert weiter, ist aber als veraltet markiert (Header `Deprecation: true`) und arbeitet jetzt auf Stapeln. Bitte auf `/api/v1/batches` umstellen. Die API-Rechte heißen jetzt „Stapel lesen“ (`batches.read`) und „Stapel anlegen“ (`batches.write`), die Webhook-Ereignisse `batch.request_created`, `batch.request_completed` und `batch.request_cancelled`; vorhandene Schlüssel und Abos werden beim Update umgestellt. Offene ToDos werden zu Stapeln mit derselben ID.
- Neu: Werte eigener Zusatzfelder erscheinen im Inventar wie Tags, z. B. „Herkunft: LOG-IN“, in „Alle Keys“ und „Nach Person“. Im Tag-Auswahlfeld lässt sich nach ihnen filtern, ein Klick auf einen Tag oder Feldwert in der Liste filtert ebenfalls. In der Suche von „Nach Person“ zählen Tags und Feldwerte mit.
- Neu: Bei jedem Zusatzfeld gibt es den Schalter „Als Tag zeigen“ (global und pro Tenant überschreibbar), vorhandene Felder sind eingeschaltet. Ja/Nein-Felder erscheinen nur bei „Ja“, mit der Bezeichnung als Tag.

## 0.14.2 · 2026-12-01
- Behoben: Bei Zusatzfeldern vom Typ „Auswahl“ ließ sich im Feld „Optionen“ kein Komma tippen, sodass sich mehrere Optionen nicht eintragen ließen. Das gilt für globale Zusatzfelder ebenso wie für eigene und geerbte Zusatzfelder eines Tenants.
- Verbessert: Das Notfallblatt heißt jetzt „Breakglassliste“, der Button in der Key-Ansicht und im Wizard „Breakglassliste erstellen“.
- Verbessert: In der Breakglassliste gibt es bei „MFA-Methode“ jetzt auch „E-Mail“ zur Auswahl.

## 0.14.1 · 2026-12-01
- Neu: Die Nutzung eines vorhandenen Keys lässt sich nachträglich ändern (Key-Ansicht → „Nutzung ändern …“): persönlich, geteilt oder Breakglass, in jede Richtung. So wird etwa ein selbst registrierter Notfall-Key zum Breakglass-Key und bekommt das Notfallblatt. Geteilt und Breakglass verlangen einen Verwahrer, persönlich geht nur mit höchstens einem Konto auf dem Key. In Entra ändert sich nichts; jede Änderung steht im Audit-Log und ist als Webhook- und Mail-Ereignis abonnierbar. Nötig ist das Recht „Keys registrieren“.
- Sicherheit: Verlangt ein Tenant die Vier-Augen-Freigabe für Breakglass-Keys, braucht auch das nachträgliche Kennzeichnen als Breakglass eine Freigabe. Einem aktiven Breakglass-Key die Kennzeichnung zu nehmen braucht eine Freigabe, solange der Vier-Augen-Schutz beim Entfernen an ist, damit sich der Schutz nicht durch Umkennzeichnen umgehen lässt.
- Behoben: Scheiterte im Einrichtungsassistenten die Microsoft-Anmeldung auf dem Server (z. B. weil der Server Microsoft nicht erreicht), zeigte das Anmeldefenster nur „Fehler 500“ und der Assistent „Kein Anmeldevorgang aktiv“. Jetzt nennen beide Fenster die Ursache, und „Erneut versuchen“ startet sauber neu.
- Verbessert: Unerwartete Serverfehler erscheinen in der Oberfläche als verständliche Meldung mit Hinweis auf das Server-Protokoll statt als „Fehler 500“.
- Verbessert: Fehlt beim Anlegen der App-Registrierung die Berechtigung, sagt die Meldung jetzt ausdrücklich, dass Anwendungsadministrator nicht reicht und Globaler Administrator oder Administrator für privilegierte Rollen nötig ist.
- Behoben: Das Menü von „Exportieren“ verschwand in der Rollout-Übersicht hinter der großen Übersichtskarte. Aufklappmenüs liegen jetzt immer über dem Seiteninhalt, auch auf dem Handy, und klappen nach oben auf, wenn unten der Platz fehlt.

## 0.14.0 · 2026-11-27
- Neu: Die Oberfläche gibt es jetzt auch auf Englisch. Die Sprache richtet sich zunächst nach dem Browser, lässt sich über das Globus-Symbol (im Menü unten, auf der Anmeldeseite und bei „Passkeys erklärt“) umschalten und wird je Benutzer gespeichert.
- Neu: Auch Meldungen und Fehlermeldungen des Servers, Exporte (Excel, CSV), PDF-Berichte und die Rollenbeschreibungen erscheinen in der Sprache der Oberfläche.
- Neu: PIN-Briefe, Mail-Berichte, Mail-Alarme und Webhooks gibt es auf Deutsch oder Englisch. Die Sprache steht im Erscheinungsbild (Partner-Vorgabe, je Tenant für die PIN-Briefe überschreibbar), Standard bleibt Deutsch. Der Link zur Infoseite im Brief öffnet sie in derselben Sprache.
- Neu: Der Agent spricht ebenfalls Englisch. Hinweise am Key (abziehen, einstecken, berühren) und Fehlermeldungen kommen in der Sprache der Oberfläche, das Tray-Symbol mit Status, Kopplung und Einstellungen folgt der Anzeigesprache von Windows.
- Neu: Optionale Lebenszyklus-Erinnerungen, je Tenant einzeln einschaltbar und standardmäßig aus (Tenant-Einstellungen → „Lebenszyklus-Erinnerungen“): Keys lange nicht benutzt (Schwelle einstellbar, Standard 180 Tage, letzte Nutzung laut Entra, Breakglass-Keys ausgenommen), Personen ohne Ersatz-Key, ausgeschiedene Personen mit aktivem Key (Konto in Entra deaktiviert oder gelöscht) und gesperrte oder ausgemusterte Keys, deren Passkey in Entra noch angemeldet ist.
- Neu: Offene Erinnerungen stehen unter „Handlungsbedarf“ auf der Übersicht und auf der neuen Seite „Erinnerungen“ (Menüpunkt erscheint, sobald ein Tenant sie nutzt). Einzelne Fälle lassen sich mit Begründung ausblenden und wieder einblenden.
- Neu: Neue Fälle meldet die Plattform einmal je Art als Ereignis. Unter Benachrichtigungen lassen sie sich als Webhook oder Mail-Alarm abonnieren (Gruppe „Erinnerungen“); die Mail listet die Betroffenen auf.
- Neu: Für Personen ohne Ersatz-Key kann automatisch ein ToDo entstehen. Es erledigt sich, sobald die Person einen zweiten Key bekommt.
- Neu: Lese-API GET /api/v1/reminders (Recht „Kennzahlen lesen“).
- Sicherheit: Neue Mail- und Webhook-Ereignisse für sicherheitsrelevante Änderungen: Plattform-Benutzer angelegt oder geändert, Rolle geändert, Schutz geändert (Vier-Augen für Breakglass, geschützte Konten), Anmeldeeinstellungen geändert, API-Schlüssel angelegt oder in den Rechten geändert, Agent gekoppelt und TAP erzeugt. So fällt auf, wenn jemand die Vier-Augen-Freigabe abschaltet oder sich ein zweites Konto anlegt. Abos mit „alle Ereignisse“ bekommen diese Ereignisse ab jetzt mit.
- Sicherheit: Webhooks gehen nicht mehr an link-lokale Adressen wie 169.254.169.254 (Cloud-Metadaten), auch nicht über einen Hostnamen, der dorthin zeigt.
- Sicherheit: Ein Kopplungscode für den Agent gilt auch bei zwei gleichzeitigen Versuchen garantiert nur einmal.
- Sicherheit: Die Weboberfläche sendet eine strenge Content-Security-Policy (nur eigene Skripte). Das Druckfenster der Notfallcodes kommt dafür ohne eingebettetes Skript aus.
- Sicherheit: Koppeln, Entkoppeln und das Ändern der automatischen Updates im Agent verlangen jetzt die Bestätigung als Administrator per UAC. Bisher reichte ein Administratorkonto ohne erhöhte Rechte, damit hätte Schadsoftware im Benutzerkonto den Agent still an einen fremden Server koppeln können. Standardbenutzer können mit Administrator-Anmeldedaten bestätigen.
- Sicherheit: Der Updater prüft die Hosting-Einstellungen strenger, bevor er sie in die .env schreibt (keine geschweiften Klammern, nur bekannte TLS-Formen, kein Zeilenumbruch am Ende).
- Neu: Demo mit Beispieldaten ohne Entra-Anbindung zum Ausprobieren: `docker compose -f docker-compose.demo.yml up`, danach http://localhost:8099.
- Neu: Das README ist jetzt englisch (deutsche Fassung in README.de.md). Dazu kommen CONTRIBUTING, SECURITY (Sicherheitslücken melden), ein Code of Conduct sowie Vorlagen für Issues und Pull Requests.
- Verbessert: Automatische Ende-zu-Ende-Tests bei jeder Änderung. Im Browser werden Anmeldung (auch lokales Konto mit Passkey), Agent koppeln, Key registrieren mit PIN-Brief, Inventar, Rollout und alle Hauptseiten geprüft, auch gegen den Docker-Stack. Auf Windows wird das Agent-MSI installiert, Dienst und Tray-App gestartet und über HTTPS gekoppelt. Fehler wie der Tray-Absturz in 0.11.1 fallen so vor dem Release auf.

## 0.13.0 · 2026-11-27
- Neu: Menüpunkt „Sicherheitshinweise“. Pro Yubico-Sicherheitshinweis (z. B. EUCLEAK YSA-2024-03) steht dort, wie viele Keys und Personen betroffen sind, wie Yubico ihn einstuft, ob er Passkeys betrifft und was zu tun ist. Darunter die Liste der Keys mit Person bzw. Verwahrer, Status und Tenant, ohne Tenant-Auswahl auch das Partnerlager. Export als Excel oder CSV, für alle Hinweise oder einen einzelnen.
- Neu: Im Inventar filtert die Auswahl „Von Sicherheitshinweis betroffen“ nach Keys mit Hinweis zu Passkeys, nach irgendeinem Hinweis oder nach einem bestimmten Hinweis. „Im Inventar filtern“ auf der neuen Seite springt direkt dorthin.
- Verbessert: Die Hinweise berücksichtigen jetzt Reihe und Modell, nicht nur die Firmware. Ein YubiKey Bio 5.7.1 ist zum Beispiel noch von EUCLEAK betroffen, ein YubiKey 5 mit 5.7.1 nicht. Neu in der Liste: YSA-2025-02, YSA-2024-02, YSA-2020-05, YSA-2020-04 und YSA-2019-02.
- Verbessert: Die Kachel „Keys mit Sicherheitshinweis“ auf der Übersicht und der Eintrag unter „Handlungsbedarf“ führen auf die neue Seite. Am einzelnen Key steht zu jedem Hinweis die Empfehlung.
- Neu: Lese-API GET /api/v1/advisories (Recht „Kennzahlen lesen“).
- Neu: Der Agent wird künftig kostenlos über die SignPath Foundation signiert (Open-Source-Programm) statt über Azure. Bis die Signierung eingerichtet ist, bleibt das MSI wie bisher unsigniert.
- Sicherheit: Ein signierter Agent prüft bei Updates zusätzlich, dass das MSI wirklich der Agent-Installer ist. Nötig, weil die SignPath Foundation viele Projekte unter demselben Namen signiert.
- Neu: Der Yubikey Lifecycle Manager ist Open Source unter der Lizenz AGPL-3.0.
- Verbessert: Das README hat eine „Code signing policy“ mit Rollen und Datenschutzaussage.

## 0.12.1 · 2026-11-27
- Neu: „Passkeys erklärt“ hat in der Endbenutzer-Ansicht einen Abschnitt „Warum Sie Ihren Key nicht verleihen“. Ein Vergleich mit dem Haustürschlüssel und ein Beispielprotokoll zeigen, dass alles unter dem eigenen Namen läuft; dazu, wie Vertretung richtig geht. Direkt verlinkbar mit /passkey#verleihen.
- Verbessert: Die Hinweisliste im PIN-Brief sagt jetzt standardmäßig „Key und PIN nie verleihen oder weitergeben“. Angepasste Hinweislisten bleiben unverändert.
- Neu: Beim CSV-Import für Wareneingang und Partnerlager gibt es „Beispiel-CSV herunterladen“. Die Datei zeigt genau das erwartete Format (Semikolon, UTF-8, Excel-tauglich) mit allen Spalten, inklusive der Zusatzfelder des gewählten Lagers, und drei Beispielzeilen mit gültigen Werten.

## 0.12.0 · 2026-11-27
- Neu: Der PIN-Brief kann jetzt mehrere Seiten haben. Im Brief-Editor legt „Seite hinzufügen“ unter dem Blatt eine neue Seite an, alternativ zieht man den Baustein „Neue Seite“ an die gewünschte Stelle. Der Umbruch zwischen zwei Seiten lässt sich wie ein Baustein verschieben oder mit „Seite entfernen“ wieder auflösen. Höchstens 6 Seiten.
- Verbessert: Im PDF steht auf jeder Seite „Seite x von y“. Seiten ohne Inhalt (z. B. weil alle Bausteine nur in der anderen Variante erscheinen) fallen weg.

## 0.11.3 · 2026-11-27
- Behoben: Koppeln scheiterte mit „Requested registry access is not allowed“ und bei https:// teils mit TLS-Fehlern. Der Dienst hat beim Prüfen der Administratorrechte die Identität der Tray-App übernommen und durfte danach weder Registry noch Zertifikate noch Logdateien lesen. Er prüft die Rechte jetzt, ohne die Identität zu wechseln.
- Verbessert: „Server nicht erreichbar“ erscheint beim Koppeln nur noch bei echten Netzwerkfehlern.
- Verbessert: Der Menüpunkt „Passkey-Rollout“ heißt jetzt „Rollout Übersicht“, ebenso der Seitentitel und die Excel-/CSV-Exporte. Die Adresse /rollout bleibt gleich.

## 0.11.2 · 2026-11-27
- Behoben: Das Tray-Symbol des Agents 0.11.1 stürzte direkt beim Start ab und erschien deshalb nicht. Der Agent-Dienst selbst lief weiter.

## 0.11.1 · 2026-11-26
- Neu: Im Passkey-Rollout zeigt das Personenfenster bei Windows Hello, Authenticator-App und Platform Credential das zugehörige Gerät aus Entra: Name, Modell, Betriebssystem mit Version, Join-Art, Konformität und letzte Aktivität, dazu ein Link „in Entra öffnen“.
- Behoben: Bei Windows Hello for Business fehlte das Gerät oft, weil Entra es nur bei der Einzelabfrage einer Methode mitliefert.
- Verbessert: Kennt der Server die Kopplung eines Agents nicht mehr (z. B. nach dem Entkoppeln in der Weboberfläche), sagt das Tray-Symbol einmal Bescheid. Ein Klick auf die Meldung öffnet direkt das Koppeln-Fenster.
- Behoben: Scheitert beim Koppeln der HTTPS-Verbindungsaufbau, nennt der Agent jetzt den eigentlichen Grund (z. B. nicht vertrauenswürdiges Stammzertifikat) statt pauschal „kein HTTPS“.
- Behoben: Mit der internen Zertifizierungsstelle (https://localhost) scheiterte das Koppeln, weil deren Zertifikate keine Sperrliste haben. Fehlt die Sperrinformation, akzeptiert der Agent das Zertifikat jetzt wie ein Browser; gesperrte oder nicht vertrauenswürdige Zertifikate lehnt er weiterhin ab.
- Verbessert: Das Installationsskript holt das Stammzertifikat der internen Zertifizierungsstelle bei jedem Lauf neu, damit es immer zum laufenden Server passt.

## 0.11.0 · 2026-11-26
- Sicherheit: Aktive Breakglass-Keys lassen sich nicht mehr von einer Person allein sperren, zurücksetzen oder um ein Konto erleichtern. Ein zweiter Admin mit dem Recht „Breakglass freigeben“ muss den Antrag unter „Freigaben“ freigeben (gilt 24 Stunden, einmal). Standardmäßig für alle Tenants an; abschalten darf nur, wer „Geschützte Konten bearbeiten“ hat.
- Sicherheit: Über die API lassen sich aktive Breakglass-Keys nicht sperren.
- Neu: Notfallblatt für den versiegelten Umschlag. Beim Anlegen eines Breakglass-Keys und jederzeit an der Key-Ansicht lassen sich weitere Notfallkonten (z. B. Amazon, Registrar) mit Benutzername, Passwort, MFA-Methode und Beschreibung eintragen und ausdrucken. Die Angaben werden nirgends gespeichert, weder im Browser noch auf dem Server.
- Neu: Der PIN-Brief wird jetzt per Baukasten gestaltet (Globale Einstellungen bzw. Tenant → „PIN-Brief gestalten“). Bausteine wie Überschrift, Text, Hinweiskasten, Anleitung oder Trennlinie lassen sich aufs Blatt ziehen, verschieben, halb breit nebeneinander stellen und mit Platzhaltern füllen. Jeder Baustein kann nur im Brief mit Initial-PIN oder nur mit dauerhafter PIN erscheinen. Mit Rückgängig und PDF-Vorschau.
- Verbessert: Wird der PIN-Wechsel erzwungen, ist die PIN im Brief deutlich als Initial-PIN gekennzeichnet (oranger gestrichelter Rahmen, „Nur für die erste Anmeldung“).
- Neu: Der PIN-Brief erklärt immer, wie man die PIN später selbst ändert (Windows, Mac, Yubico Authenticator).
- Behoben: Im PIN-Brief lief der Text „Sicherheitsschlüssel“ in der Abbildung aus dem Rahmen. Lange Texte vergrößern die Karten jetzt, statt überzulaufen; zu lange Briefe gehen auf einer zweiten Seite weiter.
- Hinweis: Bisher angepasste Brieftexte werden automatisch in die Bausteine übernommen.
- Verbessert: Unter „Adresse und Zertifikat“ erklärt jede Betriebsart und jede Zertifikatsart, was sie macht und wann sie passt. Die aktuelle Einstellung ist markiert.
- Behoben: Der Agent ließ sich auf manchen PCs nicht koppeln („Unknown error (0x1770)“), weil Windows die Verschlüsselung des Agent-Tokens ablehnte. Er speichert es dann ohne diese Verschlüsselung; die Datei ist nur noch für SYSTEM und Administratoren lesbar.
- Verbessert: Beim Koppeln erklärt der Agent typische Adressfehler, z. B. https:// auf Port 8080, ein nicht vertrauenswürdiges Zertifikat oder eine abgelehnte Verbindung.

## 0.10.1 · 2026-11-25
- Behoben: Das Update per Klick bringt jetzt alle Container auf die neue Version, auch Updater, Caddy und Datensicherung. Bisher wurde nur der Server ausgetauscht.

## 0.10.0 · 2026-11-20
- Neu: Adresse und Zertifikat in der Oberfläche ändern (Globale Einstellungen → Adresse und Zertifikat): DNS-Name, weitere Namen, Ports, Betriebsart. Vorher wird geprüft, bei Fehlern bleibt der alte Stand.
- Neu: Zertifikate: interne Zertifizierungsstelle, eigenes Zertifikat hochladen (auch Wildcard), Let's Encrypt und Let's Encrypt per DNS (Cloudflare, Hetzner, IONOS, netcup, Azure DNS, Route 53, DigitalOcean), auch für interne Server und andere Ports.
- Neu: Das eigene Zertifikat lässt sich per API tauschen (Recht „HTTPS-Zertifikat tauschen“), z. B. automatisch aus der Firmen-PKI.
- Neu: Bei einer neuen Adresse trägt die Plattform sie nach einer Microsoft-Anmeldung selbst in Entra ein, und verbundene Agents ziehen automatisch um.
- Verbessert: Neue Windows-Installationen laufen standardmäßig unter https://localhost; das Stammzertifikat wird in Windows eingetragen.
- Verbessert: Globale Einstellungen sind in Bereiche aufgeteilt (Allgemein, Adresse und Zertifikat, Anmeldung und Sicherheit, Updates, API).

## 0.9.3 · 2026-11-20
- Verbessert: Der Versionsverlauf öffnet sich mit einem Klick auf die Versionsangabe unten in der Seitenleiste. Der eigene Menüpunkt unter „Hilfe“ entfällt.
- Neu: Unten in der Seitenleiste erscheint das Profilbild aus Microsoft 365, sonst wie bisher die Initialen.
- Verbessert: „Nacherfassen“ steht im Inventar direkt beim betroffenen Key statt oben als allgemeiner Knopf.
- Verbessert: „Passkeys erklärt“ ohne den Knopf „Wie Endbenutzer öffnen“, der öffentliche Link lässt sich weiterhin kopieren.
- Neu: Brief-Editor unter „Erscheinungsbild der Dokumente“. Alle Texte des PIN-Briefs lassen sich anpassen, mit Platzhaltern wie {{Vorname}} oder {{Seriennummer}} und einer Live-Vorschau als PDF. Tenants können einzelne Texte überschreiben.
- Verbessert: Der PIN-Brief hat ein neues, helles Design passend zur App. Rahmen statt farbiger Flächen sparen beim Drucken Toner.
- Behoben: In „Passkeys erklärt“ sind die Schritte unter „Am PC anmelden“ jetzt mit 1 bis 4 nummeriert.
- Behoben: „Sicherheitsupdates der Container – Jetzt einspielen“ schlug unter Docker Desktop für Windows fehl.

## 0.9.2 · 2026-11-20
- Neu: Rechte pro API-Schlüssel, ähnlich wie Rollen. Jeder Schlüssel bekommt eigene Lese- und Schreibrechte (Inventar, Zuweisungen, Kennzahlen, ToDo-Liste, Audit-Log), kombiniert mit allen oder ausgewählten Tenants. Vorlagen: „Nur lesen“, „Lesen + ToDo“, „Lesen + Schreiben“; „Keys sperren“ wird immer einzeln vergeben.
- Neu: Über die API lassen sich jetzt Tags, Zusatzfelder und Notiz eines Keys pflegen und Keys sperren, z. B. aus dem Ticketsystem bei Verlust. Jede Änderung steht im Audit-Log.
- Neu: Das Audit-Log ist über die API abrufbar, z. B. für ein SIEM.
- Verbessert: Bestehende Schlüssel behalten beim Update genau ihre bisherigen Rechte.

## 0.9.1 · 2026-11-20
- Neu: Versionsverlauf in der App. Unter „Hilfe“ steht jetzt, was sich mit jeder Version geändert hat.
- Neu: Die Übersicht zeigt, welche Version läuft und ob ein Update bereitsteht, mit direktem Weg zum Update.
- Neu: Erscheinungsbild der Dokumente: „Farbe aus Logo“ schlägt bis zu drei Farben aus dem hochgeladenen Logo als Akzentfarbe vor.
- Verbessert: Das Logo in der Seitenleiste ist größer.
- Verbessert: Lokale Konten heißen einheitlich „Lokales Konto (Passkey)“ (empfohlen) und „Lokales Konto (Passwort + TOTP)“.
- Neu: Die Tray-App des Agents im selben Design wie die Weboberfläche. Darstellung Dunkel, Hell oder wie Windows.
- Neu: Passkey-Rollout zeigt bei Windows Hello das Gerät, z. B. „LAPTOP-TIMO (Windows)“.
- Behoben: Passkeys im Microsoft Authenticator oder in Windows Hello wurden als Sicherheitsschlüssel gezählt.
- Sicherheit: Die Container bekommen täglich um 4 Uhr Sicherheitsupdates. Das Server-Image ist schlanker, die Images werden auf Schwachstellen geprüft und bei Bedarf automatisch neu gebaut.
- Sicherheit: Das Agent-MSI kann signiert werden. Ein signierter Agent nimmt dann nur noch Updates vom selben Unterzeichner an.

## 0.9.0 · 2026-11-20
- Neu: Notfallcodes für Owner. Einmal-Anmeldecodes zum Ausdrucken, falls kein YubiKey zur Hand ist.
- Behoben: Der Bestätigungsdialog (z. B. beim Entfernen einer Anmeldemethode) lag hinter dem offenen Personen-Dialog.

## 0.8.4 · 2026-11-20
- Verbessert: Breite Bildschirme werden voll genutzt. Die Übersicht ordnet die Kacheln ab 1800 Pixeln in sechs Spalten an.
- Verbessert: Die Kachel „Abdeckung Zielgruppe“ sagt, wer gezählt wird, und führt direkt zur Einstellung der Zielgruppe.
- Behoben: Ohne festgelegte Zielgruppe zählten auch Gastkonten mit.

## 0.8.3 · 2026-11-20
- Verbessert: Bei der Anmeldung wird standardmäßig nicht mehr geprüft, ob mit YubiKey angemeldet wurde. Die Prüfung lässt sich wieder einschalten.

## 0.8.2 · 2026-11-20
- Behoben: Der Setup-Assistent meldete fälschlich fehlende Berechtigungen, weil er ein veraltetes Token prüfte.

## 0.8.1 · 2026-11-20
- Verbessert: Der Setup-Assistent meldet sich direkt bei Microsoft an, statt einen Gerätecode abzufragen.
- Verbessert: Wird eine Anmeldung abgelehnt, steht dabei, welche Methode verwendet wurde. Ein Klick startet die Anmeldung mit YubiKey neu.

## 0.8.0 · 2026-11-20
- Neu: Design „Bento“ mit dunkler Ansicht als Vorgabe, hell umschaltbar, und ein animiertes Logo.
- Neu: „Passkeys erklärt“ ist in die App eingebunden. Den öffentlichen Link für Endbenutzer gibt es weiterhin.
- Sicherheit: Härtung nach Security-Audit, geschützte Konten, verschlüsselte Datensicherungen, Erneuerung des App-Zertifikats.

## 0.7.0 · 2026-11-19
- Neu: Passkey-Rollout. Übersicht, wer welche Anmeldemethoden hat, befristete Zugangspässe (TAP) erzeugen und unsichere Methoden entfernen.

## 0.6.0 · 2026-11-19
- Neu: Key-Detail mit allen Konten, die auf dem Key liegen.
- Behoben: Das Zurücksetzen greift nur noch, wenn der richtige Key eingesteckt ist.

## 0.5.1 · 2026-11-19
- Neu: Infoseite „Passkeys erklärt“ mit Animationen, umschaltbar zwischen Endbenutzer und Techniker. Der PIN-Brief verlinkt darauf.
- Neu: Mail-Alarme mit wählbaren Ereignissen unter „Benachrichtigungen“.
- Verbessert: Frischeres Design und ein gemeinsames Inventar für alle Keys.

## 0.5.0 · 2026-11-19
- Neu: Einstellungen des Agents im Tray und zuverlässiges automatisches Update des Agents, steuerbar über die Plattform.

## 0.4.0 · 2026-11-19
- Neu: Übersicht „Wer hat welchen Key“ mit Export als Excel, CSV und PDF.
- Neu: Eigenes Logo und eigene Farben für PIN-Briefe, Berichte und Exporte.
- Neu: Betrieb auf einem eigenen Server mit Installationsskript, automatischem HTTPS und Datensicherung.

## 0.3.0 · 2026-11-19
- Neu: Geteilte Keys, Nacherfassen, ToDo-Liste, Vier-Augen-Freigabe für Breakglass-Keys, Webhooks und Mail-Berichte.

## 0.2.1 · 2026-11-19
- Neu: Stapelregistrierung, um viele Personen nacheinander mit Keys zu versorgen.
- Verbessert: Überarbeitete Bedienung mit Icons, Hinweisen, hellem und dunklem Modus und mobiler Navigation.

## 0.2.0 · 2026-11-19
- Erste Version: Tenants anbinden, Inventar, Registrierungsprofile, Registrierung per Assistent, PIN-Brief, Übersicht und Lese-API.
- Neu: Eigene Rollen, Partnerlager, lokale Benutzer mit Passkey-Anmeldung und Update per Klick.
