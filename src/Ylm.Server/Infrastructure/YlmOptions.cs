namespace Ylm.Server.Infrastructure;

public sealed class YlmOptions
{
    public const string Section = "Ylm";

    /// <summary>Public base URL (https://ylm.example.com). Used for redirect URIs. Falls back to the setup value.</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>
    /// Geheimnis (mindestens 32 Zeichen, liegt in .env außerhalb des Datenordners), mit dem die Data-Protection-Schlüssel
    /// im Datenordner verschlüsselt werden. Ohne Wert liegen sie wie bisher unverschlüsselt dort.
    /// </summary>
    public string? DataProtectionKey { get; set; }

    /// <summary>
    /// Umfang der Graph-Berechtigungen: "full" (Standard, UserAuthenticationMethod.ReadWrite.All) oder "passkeys"
    /// (nur UserAuthMethod-Passkey.ReadWrite.All plus Lesen der Methoden; TAP und Entfernen anderer Methoden sind dann aus).
    /// </summary>
    public string GraphPermissionMode { get; set; } = "full";

    public bool PasskeyPermissionsOnly => string.Equals(GraphPermissionMode?.Trim(), "passkeys", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Entra" (default) or "Development" (local fake login, only in the Development environment).</summary>
    public string AuthMode { get; set; } = "Entra";

    /// <summary>
    /// Zusätzlich die Anmeldemethode (amr claim) der Admins prüfen. Standard aus: welche Methoden gelten,
    /// regelt der Tenant-Betreiber in Entra (Bedingter Zugriff, Authentifizierungsstärken).
    /// </summary>
    public bool RequirePhishingResistantSignIn { get; set; }

    /// <summary>App-Zertifikat vor dem Ablauf selbst erneuern (Graph addKey). Aus: nur warnen.</summary>
    public bool AutoRenewAppCertificate { get; set; } = true;

    /// <summary>So viele Tage vor dem Ablauf warnt die Plattform und erneuert das App-Zertifikat.</summary>
    public int AppCertificateRenewalDays { get; set; } = 30;

    /// <summary>amr values accepted as phishing resistant. Entra sends "fido" for FIDO2/passkeys.</summary>
    public string[] PhishingResistantAmrValues { get; set; } = ["fido"];

    /// <summary>Directory for secrets (certificate, keys). Mount as a volume in Docker.</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>Default Entra sync interval in minutes for new tenants.</summary>
    public int DefaultSyncIntervalMinutes { get; set; } = 60;

    /// <summary>Days tenant data is kept after offboarding before it is deleted.</summary>
    public int OffboardingRetentionDays { get; set; } = 30;

    /// <summary>Extra YubiKey AAGUIDs to treat as YubiKeys in tenant checks.</summary>
    public string[] AdditionalYubiKeyAaguids { get; set; } = [];

    /// <summary>Graph base URL (overridable for tests).</summary>
    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com";

    /// <summary>Login authority host (overridable for sovereign clouds).</summary>
    public string LoginAuthority { get; set; } = "https://login.microsoftonline.com";

    /// <summary>Täglich auf GitHub nach einer neuen Version suchen.</summary>
    public bool UpdateCheckEnabled { get; set; } = true;

    /// <summary>GitHub-Repository mit den Releases (owner/name).</summary>
    public string UpdateRepository { get; set; } = "PanPakaPancake/Yubikey-Lifecycle-Manager";

    /// <summary>GitHub-API (für GitHub Enterprise oder Tests änderbar).</summary>
    public string UpdateApiBaseUrl { get; set; } = "https://api.github.com";

    /// <summary>Ordner mit dem mitgelieferten Agent-MSI und version.txt (Standard: &lt;App&gt;/agent).</summary>
    public string? AgentPackageDirectory { get; set; }

    /// <summary>Adresse des Updater-Containers (z. B. http://updater:8090). Leer = kein Update per Klick.</summary>
    public string? UpdaterUrl { get; set; }

    /// <summary>Gemeinsames Geheimnis mit dem Updater-Container.</summary>
    public string? UpdaterToken { get; set; }

    /// <summary>
    /// Absender, deren X-Forwarded-For/-Proto/-Host-Header gelten (IP-Adressen oder Netze in CIDR-Schreibweise).
    /// Leer = Loopback und private Netze (Docker, Caddy, Reverse Proxy im internen Netz). "*" = allen vertrauen (alte Voreinstellung).
    /// </summary>
    public string[] TrustedProxies { get; set; } = [];

    /// <summary>
    /// Demo mit Beispieldaten ohne Entra-Anbindung (docker-compose.demo.yml). Nur mit eigener, leerer Datenbank;
    /// eine eingerichtete Installation startet nicht im Demo-Modus.
    /// </summary>
    public bool DemoMode { get; set; }

    /// <summary>Run background jobs (sync, retention). Disabled in tests.</summary>
    public bool EnableBackgroundJobs { get; set; } = true;
}
