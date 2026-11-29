namespace Ylm.Agent.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Der Autostart-Eintrag (HKLM\...\Run) gilt für alle Benutzer; wer "Mit Windows starten" abgewählt hat, bekommt kein Tray-Symbol.
        if (args.Contains("--autostart") && !TraySettings.AutoStart) return;
        ApplicationConfiguration.Initialize();
        // Tray in der Anzeigesprache von Windows (Deutsch oder Englisch, sonst Deutsch).
        using var language = Ylm.Contracts.Localization.L.Use(System.Globalization.CultureInfo.CurrentUICulture.Name);
        // Vorschaubilder für Pull Requests und Doku (läuft in der CI auf dem Windows-Runner).
        if (args.Length >= 2 && args[0] == "--screenshots")
        {
            using var german = Ylm.Contracts.Localization.L.Use(Ylm.Contracts.Localization.L.German); // Bilder der Doku sind deutsch
            Screenshots.Run(args[1]);
            return;
        }
        // Erhöhte Instanz für eine einzelne Aktion (Koppeln, Entkoppeln, Auto-Update), ohne Tray-Symbol und ohne Einzelinstanz-Sperre.
        if (args.Length >= 2 && args[0] == Elevation.Arg)
        {
            Theme.Load();
            Application.Run(new ElevatedActionContext(args[1], args.Length >= 3 ? args[2] : null));
            return;
        }
        using var mutex = new Mutex(true, @"Local\YubikeyLifecycleManager.Tray", out var first);
        if (!first) return; // one tray per user session
        Theme.Load();
        Application.Run(new TrayContext(justUpdated: args.Contains("--updated")));
    }
}
