using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.Options;
using Ylm.Server.Infrastructure;

namespace Ylm.Server.Security;

/// <summary>
/// Schützt die Data-Protection-Schlüssel im Datenordner mit einem Geheimnis aus .env (YLM_DATA_PROTECTION_KEY).
/// Damit reichen der Datenordner oder eine unverschlüsselte Sicherung allein nicht, um App-Zertifikat, SMTP-Passwort
/// oder Webhook-Secrets zu entschlüsseln. Verfahren: AES-256-GCM, Schlüssel per HKDF-SHA256 aus dem Geheimnis.
/// </summary>
public static class KeyRingProtection
{
    public const int MinSecretLength = 32;
    private static readonly byte[] Info = "YLM DataProtection key ring v1"u8.ToArray();
    private static readonly XNamespace DpNs = "http://schemas.asp.net/2015/03/dataProtection";

    public static byte[] DeriveKey(string secret)
    {
        if (secret.Trim().Length < MinSecretLength)
            throw new InvalidOperationException($"YLM_DATA_PROTECTION_KEY ist zu kurz (mindestens {MinSecretLength} Zeichen).");
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret.Trim()), 32, salt: [], info: Info);
    }

    /// <summary>Kurzer Fingerabdruck des Schlüssels, damit sich prüfen lässt, ob der richtige Wert gesetzt ist (ohne ihn zu verraten).</summary>
    public static string Fingerprint(byte[] key) => Convert.ToHexStringLower(SHA256.HashData(key))[..12];

    public static XElement Encrypt(byte[] key, XElement plaintext)
    {
        var data = Encoding.UTF8.GetBytes(plaintext.ToString(SaveOptions.DisableFormatting));
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var cipher = new byte[data.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        using (var aes = new AesGcm(key, tag.Length)) aes.Encrypt(nonce, data, cipher, tag, Info);
        return new XElement("encryptedKey",
            new XAttribute("version", "1"),
            new XAttribute("fingerprint", Fingerprint(key)),
            new XElement("value", Convert.ToBase64String([.. nonce, .. cipher, .. tag])));
    }

    public static XElement Decrypt(byte[] key, XElement encrypted)
    {
        var raw = Convert.FromBase64String((string?)encrypted.Element("value") ?? throw new CryptographicException("Verschlüsselter Schlüssel ohne Inhalt."));
        var nonceLen = AesGcm.NonceByteSizes.MaxSize;
        var tagLen = AesGcm.TagByteSizes.MaxSize;
        if (raw.Length < nonceLen + tagLen) throw new CryptographicException("Verschlüsselter Schlüssel ist beschädigt.");
        var plain = new byte[raw.Length - nonceLen - tagLen];
        try
        {
            using var aes = new AesGcm(key, tagLen);
            aes.Decrypt(raw.AsSpan(0, nonceLen), raw.AsSpan(nonceLen, plain.Length), raw.AsSpan(raw.Length - tagLen), plain, Info);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new CryptographicException(
                $"Data-Protection-Schlüssel lässt sich nicht entschlüsseln: YLM_DATA_PROTECTION_KEY passt nicht (erwartet Fingerabdruck {(string?)encrypted.Attribute("fingerprint")}, gesetzt {Fingerprint(key)}).", ex);
        }
        return XElement.Parse(Encoding.UTF8.GetString(plain));
    }

    /// <summary>
    /// Verschlüsselt vorhandene, bisher unverschlüsselte Schlüsseldateien (Installationen vor dem Schutz). Gibt die Zahl der
    /// umgestellten Dateien zurück. Muss vor der ersten Nutzung von Data Protection laufen.
    /// </summary>
    public static int EncryptExistingKeys(string keyDirectory, byte[] key)
    {
        if (!Directory.Exists(keyDirectory)) return 0;
        var changed = 0;
        foreach (var file in Directory.EnumerateFiles(keyDirectory, "key-*.xml"))
        {
            var doc = XDocument.Load(file);
            var plain = doc.Descendants().Where(e => (string?)e.Attribute(DpNs + "requiresEncryption") == "true").ToList();
            if (plain.Count == 0) continue;
            foreach (var element in plain)
            {
                element.ReplaceWith(new XElement(DpNs + "encryptedSecret",
                    new XAttribute("decryptorType", typeof(KeyRingDecryptor).AssemblyQualifiedName!),
                    Encrypt(key, element)));
            }
            var tmp = file + ".tmp";
            doc.Save(tmp);
            File.Move(tmp, file, overwrite: true);
            changed++;
        }
        return changed;
    }
}

public sealed class KeyRingEncryptor(byte[] key) : IXmlEncryptor
{
    public EncryptedXmlInfo Encrypt(XElement plaintextElement) =>
        new(KeyRingProtection.Encrypt(key, plaintextElement), typeof(KeyRingDecryptor));
}

/// <summary>Wird von Data Protection per Reflection mit dem Service-Provider erzeugt.</summary>
public sealed class KeyRingDecryptor(IServiceProvider services) : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement)
    {
        var secret = services.GetService(typeof(IOptions<YlmOptions>)) is IOptions<YlmOptions> o ? o.Value.DataProtectionKey : null;
        if (string.IsNullOrWhiteSpace(secret))
            throw new System.Security.Cryptography.CryptographicException(
                "Die Data-Protection-Schlüssel sind verschlüsselt, aber YLM_DATA_PROTECTION_KEY ist nicht gesetzt. Wert aus der alten .env bzw. der Sicherung eintragen.");
        return KeyRingProtection.Decrypt(KeyRingProtection.DeriveKey(secret), encryptedElement);
    }
}

/// <summary>Stand des Schlüsselschutzes für die Plattform-Seite.</summary>
public sealed record KeyRingInfo(string Directory, byte[]? Key)
{
    public object Status()
    {
        var files = System.IO.Directory.Exists(Directory) ? System.IO.Directory.GetFiles(Directory, "key-*.xml") : [];
        var unprotected = files.Count(f => File.ReadAllText(f).Contains("requiresEncryption=\"true\"", StringComparison.Ordinal));
        return new { Enabled = Key is not null, Fingerprint = Key is null ? null : KeyRingProtection.Fingerprint(Key), Keys = files.Length, Unprotected = unprotected };
    }

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/platform/key-protection", async (CurrentUser cu, KeyRingInfo info) =>
        {
            await cu.RequireAsync(Ylm.Core.Permission.ManageSettings);
            return Results.Ok(info.Status());
        }).RequireAuthorization();
}
