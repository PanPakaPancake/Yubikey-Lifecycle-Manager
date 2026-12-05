# PDFsharp: Version und Lizenz

Die PIN-Briefe, Breakglasslisten und Berichte erzeugt der Server mit [PDFsharp](https://www.pdfsharp.com/).
Dieses Dokument hält fest, warum welche Version verwendet wird.

*English summary: YLM uses PDFsharp 6.2.4, the last MIT-licensed release. From 6.3 on PDFsharp is dual-licensed
(AGPL-3.0 or commercial) and refuses to run without a license call. Because YLM itself is AGPL-3.0, it can move to the
current version by declaring the AGPL license at startup. Status and decision below.*

## Ausgangslage

| Version | Lizenz | Verhalten |
|---|---|---|
| bis 6.2.4 | MIT | läuft ohne weitere Angaben |
| ab 6.3 (aktuell 6.5) | AGPL-3.0 **oder** kommerziell | ohne Lizenzangabe bricht die PDF-Erzeugung ab („The loaded license is not valid“) |

YLM steht fest auf 6.2.4, Dependabot ist für PDFsharp abgeschaltet. Neuere Versionen bringen Fehlerbehebungen,
6.2.4 bekommt keine Updates mehr. Sicherheitslücken in 6.2.4 sind Stand Dezember 2026 nicht bekannt.

## Möglichkeiten

1. **Auf 6.5 wechseln unter AGPL (Empfehlung).** Beim Start einmal `PdfSharp.PdfSharpLicense.SetAgplLicense()`
   aufrufen. Das passt, weil YLM selbst unter AGPL-3.0 steht und der Quelltext ohnehin öffentlich ist. Wer YLM
   betreibt, hat dadurch keine zusätzlichen Pflichten. Wer YLM in ein eigenes, nicht quelloffenes Produkt einbaut,
   bräuchte für PDFsharp eine kommerzielle Lizenz – das gilt wegen der AGPL von YLM aber ohnehin schon.
2. **Bei 6.2.4 bleiben.** Kein Aufwand, aber auf Dauer ohne Updates.
3. **Andere Bibliothek** (z. B. QuestPDF, ebenfalls Community-Lizenz mit Bedingungen). Großer Umbau der Brief- und
   Berichtsvorlagen, kein klarer Vorteil.

## Entscheidung

Offen. Bis zur Entscheidung bleibt es bei 6.2.4. Bei einem Wechsel nach Möglichkeit 1 wird `SetAgplLicense()` beim
Serverstart gesetzt, ein Test prüft, dass ein Muster-PIN-Brief erzeugt wird, und `THIRD-PARTY-NOTICES` bzw. die
Lizenzangaben werden angepasst.
