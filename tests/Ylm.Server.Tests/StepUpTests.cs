using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ylm.Core;
using Ylm.Server.Data;
using Ylm.Server.Security;

namespace Ylm.Server.Tests;

/// <summary>Kritische Aktionen verlangen eine Anmeldung, die höchstens 15 Minuten zurückliegt (Step-up).</summary>
public sealed class StepUpTests : IAsyncLifetime
{
    private sealed class Clock : TimeProvider
    {
        public TimeSpan Offset { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Offset;
    }

    private readonly TestApp _app = new();
    private readonly Clock _clock = new();
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        _factory = _app.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<TimeProvider>(_clock)));
        _ = _factory.CreateClient();
        await _app.WithDbAsync(async db =>
        {
            var s = db.Installation.FirstOrDefault() ?? db.Installation.Add(new InstallationSettings()).Entity;
            s.OrganizationName = "Contoso IT";
            s.ClientId = Guid.NewGuid();
            await db.SaveChangesAsync();
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        _app.Dispose();
        return Task.CompletedTask;
    }

    private HttpClient Client()
    {
        var c = _factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://ylm.test") });
        c.DefaultRequestHeaders.Add("X-YLM-CSRF", "1");
        return c;
    }

    private async Task<HttpClient> LoginAsync(HttpClient? c = null)
    {
        c ??= Client();
        (await c.PostAsJsonAsync("/auth/dev-login", new { upn = "owner@home.example", role = PlatformRole.Owner.ToString() })).EnsureSuccessStatusCode();
        return c;
    }

    private static object Role(string name) => new { name, description = "", permissions = new[] { "ReadInventory" } };

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task Old_sign_in_needs_confirmation_before_critical_actions()
    {
        var owner = await LoginAsync();
        await Json(await owner.PostAsJsonAsync("/api/roles", Role("Frisch")));

        _clock.Offset = TimeSpan.FromMinutes(20);
        var stale = await owner.PostAsJsonAsync("/api/roles", Role("Alt"));
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
        Assert.Equal(RecentSignIn.ErrorCode, (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        // Lesen und normale Arbeit gehen weiter.
        await Json(await owner.GetAsync("/api/roles"));
        await Json(await owner.GetAsync("/api/tenants"));

        await LoginAsync(owner);
        await Json(await owner.PostAsJsonAsync("/api/roles", Role("Bestätigt")));
    }

    [Fact]
    public async Task Emergency_account_confirms_with_password_and_totp()
    {
        var owner = await LoginAsync();
        var user = await Json(await owner.PostAsJsonAsync("/api/users", new { upn = "notfall@contoso.example", displayName = "Notfall", role = "Owner", allTenants = true, loginKind = "Emergency" }));
        var link = await Json(await owner.PostAsync($"/api/users/{user.GetProperty("id").GetGuid()}/setup-link", null));
        var token = link.GetProperty("url").GetString()!.Split('#')[1];
        var c = Client();
        var totp = await Json(await c.PostAsJsonAsync("/auth/account-setup/totp", new { token }));
        var secret = Base32Decode(totp.GetProperty("secret").GetString()!);
        var step = Totp.CurrentStep(DateTimeOffset.UtcNow);
        const string password = "Rettungs-Schluessel-2026!";
        await Json(await c.PostAsJsonAsync("/auth/account-setup/emergency", new { token, password, code = Totp.Code(secret, step - 1) }));

        _clock.Offset = TimeSpan.FromMinutes(20);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/roles", Role("Notfall"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/me/reauth/emergency", new { password = "falsch-falsch-falsch", code = "000000" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/me/reauth/emergency", new { password, code = Totp.Code(secret, step) })).StatusCode);
        await Json(await c.PostAsJsonAsync("/api/roles", Role("Notfall")));
        // Ein Entra- oder Dev-Konto kann sich nicht per Notfall-Passwort bestätigen.
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/me/reauth/emergency", new { password, code = "000000" })).StatusCode);
    }

    [Fact]
    public void Recent_sign_in_window()
    {
        var now = DateTimeOffset.UtcNow;
        System.Security.Claims.ClaimsPrincipal At(DateTimeOffset t) => new(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(YlmClaims.AuthTime, t.ToUnixTimeSeconds().ToString())], "test"));
        Assert.True(RecentSignIn.IsRecent(At(now.AddMinutes(-14)), 15, now));
        Assert.False(RecentSignIn.IsRecent(At(now.AddMinutes(-16)), 15, now));
        Assert.False(RecentSignIn.IsRecent(At(now.AddMinutes(10)), 15, now));
        Assert.False(RecentSignIn.IsRecent(new(new System.Security.Claims.ClaimsIdentity()), 15, now));
    }

    private static byte[] Base32Decode(string s)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in s.TrimEnd('='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return [.. bytes];
    }
}
