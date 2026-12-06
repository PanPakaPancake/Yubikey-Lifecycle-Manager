using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Ylm.Contracts.Localization;
using Ylm.Server.Data;
using Ylm.Server.Rollout;
using static Ylm.Server.Pdf.Theme;

namespace Ylm.Server.Pdf;

/// <summary>Rollout-Nachweis als PDF: aktueller Stand je MFA-Stufe plus Verlauf der Tageswerte.</summary>
public static class RolloutPdf
{
    public static byte[] Create(string organizationName, string tenantName, RolloutMetric current, DateTimeOffset generatedAt, bool fromReport, IReadOnlyList<RolloutMetric> history)
    {
        YlmFontResolver.Install();
        using var doc = new PdfDocument();
        doc.Info.Title = L.T("Rollout-Nachweis");
        var page = NewPage(doc);
        var g = XGraphics.FromPdfPage(page);
        const double m = 44;
        var w = page.Width.Point - 2 * m;

        g.DrawRectangle(new XSolidBrush(Accent), 0, 0, page.Width.Point, 6);
        DrawLogo(g, m + w, 20, 140, 40);
        DrawBrandFooter(g, m, page.Height.Point - 20, w);
        Text(g, organizationName, F(9.5, true), Muted, m, 26, w - 150, 14);
        Text(g, L.T("Rollout-Nachweis: phishingresistente Anmeldung"), F(18, true), Ink, m, 40, w - 150, 24);
        Text(g, L.F($"{tenantName} · Stand {generatedAt.ToLocalTime():dd.MM.yyyy HH:mm}"), F(9.5), Muted, m, 66, w, 14);
        var y = 94.0;

        (string Label, string Value)[] kpis =
        [
            (L.T("Personen gezählt"), current.Users.ToString()),
            (L.T("Phishingresistent"), Pct(current.SecurityKey + current.OtherPasskey, current.Users)),
            (L.T("Mit Sicherheitsschlüssel"), Pct(current.SecurityKey, current.Users)),
            (L.T("Aktive Keys im Inventar"), current.ActiveKeys.ToString()),
        ];
        var tw = (w - 3 * 10) / 4;
        for (var i = 0; i < kpis.Length; i++)
        {
            var x = m + i * (tw + 10);
            g.DrawRoundedRectangle(new XPen(Line, 0.8), new XSolidBrush(XColor.FromArgb(0xf7, 0xf9, 0xfc)), x, y, tw, 56, 6, 6);
            Text(g, kpis[i].Label, F(8.5), Muted, x + 10, y + 8, tw - 20, 12);
            Text(g, kpis[i].Value, F(19, true), Ink, x + 10, y + 22, tw - 20, 26);
        }
        y += 72;

        Text(g, L.T("Aktueller Stand je Stufe"), F(11, true), Ink, m, y, w, 16);
        y += 20;
        Row(g, [L.T("Stufe"), L.T("Personen"), L.T("Anteil")], m, ref y, w, true);
        foreach (var (label, n) in new[]
        {
            (RolloutEndpoints.StageLabel("SecurityKey"), current.SecurityKey), (RolloutEndpoints.StageLabel("OtherPasskey"), current.OtherPasskey),
            (RolloutEndpoints.StageLabel("ClassicMfa"), current.ClassicMfa), (RolloutEndpoints.StageLabel("NoMfa"), current.NoMfa),
        })
            Row(g, [label, n.ToString(), Pct(n, current.Users)], m, ref y, w, false);
        y += 6;
        Text(g, (current.TargetDefined ? L.T("Gezählt: aktive Mitglieder der festgelegten Zielgruppe, ohne Gäste.") : L.T("Gezählt: alle aktiven Mitglieder des Tenants, ohne Gäste."))
            + " " + (fromReport ? L.T("Quelle: Microsoft-Bericht zu registrierten Anmeldemethoden (hängt bis zu einen Tag hinterher).") : L.T("Quelle: Anmeldemethoden je Person, direkt aus Entra gelesen.")),
            F(8.5), Muted, m, y, w, 26);
        y += 34;

        // Verlauf: Anteil phishingresistent und Anteil Sicherheitsschlüssel als zwei Linien auf derselben Prozentachse.
        Text(g, L.T("Verlauf"), F(11, true), Ink, m, y, w, 16);
        y += 22;
        if (history.Count < 2)
        {
            Text(g, L.T("Für einen Verlauf braucht es Tageswerte von mindestens zwei Tagen. Die Plattform speichert sie einmal täglich."), F(9), Muted, m, y, w, 28);
            y += 32;
        }
        else
        {
            const double chartH = 120;
            var axis = 26.0;
            var cw = w - axis;
            var pen = new XPen(Line, 0.5);
            foreach (var p in new[] { 0, 25, 50, 75, 100 })
            {
                var py = y + chartH - chartH * p / 100;
                g.DrawLine(pen, m + axis, py, m + w, py);
                g.DrawString(p + " %", F(7), new XSolidBrush(Muted), new XRect(m, py - 5, axis - 4, 10), XStringFormats.CenterRight);
            }
            var first = history[0].Day.DayNumber;
            var spanDays = Math.Max(1, history[^1].Day.DayNumber - first);
            double X(RolloutMetric r) => m + axis + cw * (r.Day.DayNumber - first) / spanDays;
            double Y(int part, int total) => y + chartH - chartH * (total == 0 ? 0 : (double)part / total);
            void DrawSeries(Func<RolloutMetric, int> part, XColor color, double width)
            {
                var pts = history.Where(r => r.Users > 0).Select(r => new XPoint(X(r), Y(part(r), r.Users))).ToArray();
                if (pts.Length >= 2) g.DrawLines(new XPen(color, width) { LineJoin = XLineJoin.Round, LineCap = XLineCap.Round }, pts);
            }
            DrawSeries(r => r.SecurityKey + r.OtherPasskey, Accent, 2);
            DrawSeries(r => r.SecurityKey, Mix(Accent, 0.45), 1.5);
            g.DrawString(history[0].Day.ToString("dd.MM.yyyy"), F(7), new XSolidBrush(Muted), new XRect(m + axis, y + chartH + 3, 80, 10), XStringFormats.TopLeft);
            g.DrawString(history[^1].Day.ToString("dd.MM.yyyy"), F(7), new XSolidBrush(Muted), new XRect(m + w - 80, y + chartH + 3, 80, 10), XStringFormats.TopRight);
            y += chartH + 18;
            g.DrawLine(new XPen(Accent, 2), m + axis, y + 5, m + axis + 16, y + 5);
            Text(g, L.T("Phishingresistent (Sicherheitsschlüssel oder anderer Passkey)"), F(8), Ink, m + axis + 22, y, 260, 12);
            g.DrawLine(new XPen(Mix(Accent, 0.45), 1.5), m + axis + 290, y + 5, m + axis + 306, y + 5);
            Text(g, L.T("Mit Sicherheitsschlüssel"), F(8), Ink, m + axis + 312, y, 160, 12);
            y += 24;
        }

        // Tabelle: höchstens ein Wert je Woche, damit ein Jahr auf wenige Seiten passt; der letzte Tag immer.
        var rows = history.Where((r, i) => i == history.Count - 1 || r.Day.DayOfWeek == DayOfWeek.Monday || history.Count <= 60).ToList();
        if (rows.Count > 0)
        {
            if (y > page.Height.Point - 120) { g.Dispose(); page = NewPage(doc); g = XGraphics.FromPdfPage(page); DrawBrandFooter(g, m, page.Height.Point - 20, w); y = 44; }
            Text(g, history.Count <= 60 ? L.T("Tageswerte") : L.T("Wochenwerte (jeweils montags)"), F(11, true), Ink, m, y, w, 16);
            y += 20;
            Row(g, [L.T("Tag"), L.T("Personen"), L.T("Phishingresistent"), L.T("Sicherheitsschlüssel"), L.T("Nur klassische MFA"), L.T("Keine MFA")], m, ref y, w, true);
            foreach (var r in rows)
            {
                if (y > page.Height.Point - 60)
                {
                    g.Dispose(); page = NewPage(doc); g = XGraphics.FromPdfPage(page); DrawBrandFooter(g, m, page.Height.Point - 20, w); y = 44;
                    Row(g, [L.T("Tag"), L.T("Personen"), L.T("Phishingresistent"), L.T("Sicherheitsschlüssel"), L.T("Nur klassische MFA"), L.T("Keine MFA")], m, ref y, w, true);
                }
                Row(g, [r.Day.ToString("dd.MM.yyyy"), r.Users.ToString(), Pct(r.SecurityKey + r.OtherPasskey, r.Users), Pct(r.SecurityKey, r.Users),
                    r.ClassicMfa.ToString(), r.NoMfa.ToString()], m, ref y, w, false);
            }
        }

        g.Dispose();
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    private static PdfPage NewPage(PdfDocument doc)
    {
        var page = doc.AddPage();
        page.Width = XUnit.FromMillimeter(210);
        page.Height = XUnit.FromMillimeter(297);
        return page;
    }

    private static string Pct(int part, int total) => RolloutMetrics.Percent(part, total) is { } p ? $"{p:0.#} %" : "–";

    private static void Row(XGraphics g, string[] cells, double x, ref double y, double w, bool header)
    {
        double[] widths = cells.Length == 3 ? [0.5, 0.25, 0.25] : [0.16, 0.14, 0.18, 0.18, 0.18, 0.16];
        if (header) g.DrawRectangle(new XSolidBrush(XColor.FromArgb(0xf1, 0xf3, 0xf7)), x, y - 2, w, 16);
        var cx = x + 4;
        for (var i = 0; i < cells.Length; i++)
        {
            var cw = w * widths[i] - 8;
            var text = cells[i];
            var font = F(8.5, header);
            while (text.Length > 3 && g.MeasureString(text, font).Width > cw) text = text[..^4] + "…";
            g.DrawString(text, font, new XSolidBrush(Ink), new XRect(cx, y, cw, 12), XStringFormats.TopLeft);
            cx += w * widths[i];
        }
        y += 16;
        g.DrawLine(new XPen(Line, 0.5), x, y - 2, x + w, y - 2);
    }
}
