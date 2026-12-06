using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Ylm.Server.Infrastructure;
using Ylm.Server.Security;

namespace Ylm.Server.Tests;

/// <summary>Schlüsselschutz: Data-Protection-Schlüssel mit YLM_DATA_PROTECTION_KEY verschlüsseln, auch nachträglich.</summary>
public sealed class KeyRingProtectionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ylm-keyring-" + Guid.NewGuid().ToString("N")[..8]);
    private const string Secret = "0123456789abcdef0123456789abcdef-test";

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private IDataProtector Protector(string? secret)
    {
        var services = new ServiceCollection();
        services.Configure<YlmOptions>(o => o.DataProtectionKey = secret);
        var dp = services.AddDataProtection().SetApplicationName("YubikeyLifecycleManager").PersistKeysToFileSystem(new DirectoryInfo(_dir));
        if (secret is not null) dp.AddKeyManagementOptions(o => o.XmlEncryptor = new KeyRingEncryptor(KeyRingProtection.DeriveKey(secret)));
        return services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>().CreateProtector("test");
    }

    [Fact]
    public void Existing_plain_keys_are_encrypted_and_stay_usable()
    {
        var protectedValue = Protector(null).Protect("geheim");
        Assert.Contains("requiresEncryption=\"true\"", File.ReadAllText(Directory.GetFiles(_dir, "key-*.xml").Single()));

        Assert.Equal(1, KeyRingProtection.EncryptExistingKeys(_dir, KeyRingProtection.DeriveKey(Secret)));
        var xml = File.ReadAllText(Directory.GetFiles(_dir, "key-*.xml").Single());
        Assert.DoesNotContain("requiresEncryption", xml);
        Assert.Contains("encryptedKey", xml);
        Assert.Equal(0, KeyRingProtection.EncryptExistingKeys(_dir, KeyRingProtection.DeriveKey(Secret)));

        Assert.Equal("geheim", Protector(Secret).Unprotect(protectedValue));
    }

    [Fact]
    public void New_keys_are_written_encrypted_and_need_the_right_secret()
    {
        var protectedValue = Protector(Secret).Protect("geheim");
        Assert.DoesNotContain("requiresEncryption=\"true\"", File.ReadAllText(Directory.GetFiles(_dir, "key-*.xml").Single()));
        Assert.Equal("geheim", Protector(Secret).Unprotect(protectedValue));
        Assert.ThrowsAny<CryptographicException>(() => Protector("ein-ganz-anderer-wert-mit-mehr-als-32-zeichen").Unprotect(protectedValue));
        Assert.ThrowsAny<CryptographicException>(() => Protector(null).Unprotect(protectedValue));
    }

    [Fact]
    public void Short_secret_is_rejected() =>
        Assert.Throws<InvalidOperationException>(() => KeyRingProtection.DeriveKey("zu-kurz"));
}
