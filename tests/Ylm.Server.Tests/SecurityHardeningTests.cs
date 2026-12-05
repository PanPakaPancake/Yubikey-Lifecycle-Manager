using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Ylm.Server.Security;

namespace Ylm.Server.Tests;

public sealed class SecurityHardeningTests
{
    [Theory]
    [InlineData("/", true)]
    [InlineData("/keys?status=Active", true)]
    [InlineData("/tenants/1#x", true)]
    [InlineData("//evil.example", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("https://evil.example", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("/\tx", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Return_url_must_be_a_local_path(string? url, bool expected) =>
        Assert.Equal(expected, AuthEndpoints.IsLocalPath(url));

    [Theory]
    [InlineData("172.18.0.5", true)]
    [InlineData("::ffff:172.18.0.5", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("192.168.65.1", true)]
    [InlineData("::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("2001:db8::1", false)]
    public void Default_proxy_trust_covers_only_private_networks(string address, bool trusted)
    {
        var ip = IPAddress.Parse(address);
        Assert.Equal(trusted, ProxyTrust.Networks([]).Any(n => n.Contains(ip)));
    }

    [Theory]
    [InlineData("169.254.169.254", true)]
    [InlineData("::ffff:169.254.169.254", true)]
    [InlineData("fe80::1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("::", true)]
    [InlineData("10.0.0.5", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2001:db8::1", false)]
    public void Webhook_targets_exclude_link_local_addresses(string address, bool blocked) =>
        Assert.Equal(blocked, Ylm.Server.Integrations.WebhookTargets.IsBlocked(IPAddress.Parse(address)));

    [Fact]
    public void Configured_proxies_replace_the_default()
    {
        var nets = ProxyTrust.Networks(["203.0.113.10, 2001:db8::/32", ""]).ToList();
        Assert.Contains(nets, n => n.Contains(IPAddress.Parse("203.0.113.10")));
        Assert.Contains(nets, n => n.Contains(IPAddress.Parse("2001:db8::5")));
        Assert.DoesNotContain(nets, n => n.Contains(IPAddress.Parse("10.0.0.1")));
        Assert.Throws<InvalidOperationException>(() => ProxyTrust.Networks(["kein-netz"]).ToList());
    }

    [Fact]
    public void Empty_setting_from_compose_keeps_the_default()
    {
        // docker-compose setzt Ylm__TrustedProxies__0 immer, ohne Wert ist es "".
        var nets = ProxyTrust.Networks([""]).ToList();
        Assert.Contains(nets, n => n.Contains(IPAddress.Parse("10.0.0.1")));
        Assert.Contains(nets, n => n.Contains(IPAddress.Parse("172.18.0.3")));
    }
}

public sealed class SecurityHeaderTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Responses_carry_security_headers()
    {
        var res = await _app.Client().GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("DENY", res.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        var csp = res.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("script-src 'self'", csp);
        Assert.DoesNotContain("unsafe-eval", csp);
    }

    [Fact]
    public async Task Agent_hub_with_invalid_token_answers_401_not_login_redirect()
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/hubs/agent/negotiate?negotiateVersion=1");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "ylma_00000000000000000000000000000000_ungueltig");
        var res = await _app.Client().SendAsync(req);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}

public sealed class InactiveAgentTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Agents_without_contact_for_the_configured_days_are_revoked()
    {
        _ = _app.Client();
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Ylm.Server.Data.YlmDbContext>();
        var owner = new Ylm.Server.Data.PlatformUser { Upn = "owner@home.example", DisplayName = "Owner", Role = Ylm.Core.PlatformRole.Owner, AllTenants = true };
        db.PlatformUsers.Add(owner);
        var now = DateTimeOffset.UtcNow;
        var old = new Ylm.Server.Data.Agent { PlatformUserId = owner.Id, MachineName = "ALT-PC", TokenHash = "x", CreatedAt = now.AddDays(-200), LastSeenAt = now.AddDays(-91) };
        var neverSeen = new Ylm.Server.Data.Agent { PlatformUserId = owner.Id, MachineName = "NIE-PC", TokenHash = "y", CreatedAt = now.AddDays(-120) };
        var recent = new Ylm.Server.Data.Agent { PlatformUserId = owner.Id, MachineName = "NEU-PC", TokenHash = "z", CreatedAt = now.AddDays(-200), LastSeenAt = now.AddDays(-5) };
        var connected = new Ylm.Server.Data.Agent { PlatformUserId = owner.Id, MachineName = "ONLINE-PC", TokenHash = "w", CreatedAt = now.AddDays(-200), LastSeenAt = now.AddDays(-150) };
        db.Agents.AddRange(old, neverSeen, recent, connected);
        await db.SaveChangesAsync();
        var registry = scope.ServiceProvider.GetRequiredService<Ylm.Server.Agents.AgentRegistry>();
        registry.Connected(new Ylm.Server.Agents.ConnectedAgent(connected.Id, owner.Id, "c1", connected.MachineName, null, now));
        var audit = scope.ServiceProvider.GetRequiredService<Ylm.Server.Audit.AuditService>();

        Assert.Equal(0, await Ylm.Server.Inventory.BackgroundJobs.RevokeInactiveAgentsAsync(db, audit, registry, 0, now, default));
        var revoked = await Ylm.Server.Inventory.BackgroundJobs.RevokeInactiveAgentsAsync(db, audit, registry, 90, now, default);

        Assert.Equal(2, revoked);
        await db.Entry(recent).ReloadAsync();
        Assert.NotNull(old.RevokedAt);
        Assert.NotNull(neverSeen.RevokedAt);
        Assert.Null(recent.RevokedAt);
        Assert.Null(connected.RevokedAt);
        Assert.Equal(2, await db.AuditEntries.CountAsync(a => a.Action == Ylm.Server.Audit.AuditActions.AgentRevoked));
    }
}
