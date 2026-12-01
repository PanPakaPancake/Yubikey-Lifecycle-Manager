using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Ylm.Core;
using Ylm.Server.Data;

namespace Ylm.Server.Tests;

/// <summary>Nutzung vorhandener Keys nachträglich ändern (persönlich, geteilt, Breakglass), mit Vier-Augen, wo der Tenant es verlangt.</summary>
public sealed class KeyUsageChangeTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private HttpClient _owner = null!;
    private Guid _tenantId, _personalKeyId, _sharedKeyId;

    public async Task InitializeAsync()
    {
        _owner = await _app.LoginAsync("owner@home.example", PlatformRole.Owner);
        await _app.WithDbAsync(async db =>
        {
            var t = new Tenant { EntraTenantId = "tenant-usage", DisplayName = "Contoso GmbH", DefaultDomain = "contoso.com" };
            db.Tenants.Add(t);
            // Selbst registrierter Notfall-Key, landet als persönlicher Key im Inventar.
            var personal = new YubiKey { TenantId = t.Id, SerialNumber = 60_000_001, Status = KeyStatus.Active };
            personal.Registrations.Add(new KeyRegistration { TenantId = t.Id, KeyId = personal.Id, EntraUserId = "u-bg", UserPrincipalName = "bg-admin@contoso.com", EntraMethodId = "m-bg" });
            var shared = new YubiKey { TenantId = t.Id, SerialNumber = 60_000_002, Status = KeyStatus.Active, Usage = KeyUsage.Shared, Custodian = "Schichtleitung" };
            shared.Registrations.Add(new KeyRegistration { TenantId = t.Id, KeyId = shared.Id, EntraUserId = "u-a", UserPrincipalName = "a@contoso.com", EntraMethodId = "m-a" });
            shared.Registrations.Add(new KeyRegistration { TenantId = t.Id, KeyId = shared.Id, EntraUserId = "u-b", UserPrincipalName = "b@contoso.com", EntraMethodId = "m-b" });
            db.Keys.AddRange(personal, shared);
            await db.SaveChangesAsync();
            (_tenantId, _personalKeyId, _sharedKeyId) = (t.Id, personal.Id, shared.Id);
        });
    }

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage res)
    {
        var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        return doc.TryGetProperty("code", out var c) ? c.GetString() : doc.GetProperty("error").GetString();
    }

    private Task SetApproval(bool registration, bool removal) => _app.WithDbAsync(async db =>
    {
        var t = await db.Tenants.FirstAsync(x => x.Id == _tenantId);
        t.RequireBreakglassApproval = registration;
        t.RequireBreakglassRemovalApproval = removal;
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task Usage_can_be_changed_in_every_direction_without_approval()
    {
        await SetApproval(false, false);
        var op = await _app.LoginAsync("op@home.example", PlatformRole.Operator);

        // Verwahrer ist Pflicht für geteilt und Breakglass.
        var missing = await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = " " });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("custodian_required", await ErrorCode(missing));

        var bg = await Json(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = " Tresor IT " }));
        Assert.Equal("Breakglass", bg.GetProperty("usage").GetString());
        Assert.Equal("Tresor IT", bg.GetProperty("custodian").GetString());

        var unchanged = await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = "Tresor IT" });
        Assert.Equal("unchanged", await ErrorCode(unchanged));

        var shared = await Json(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Shared", custodian = "Abteilungsleiter" }));
        Assert.Equal("Shared", shared.GetProperty("usage").GetString());

        var personal = await Json(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Personal", custodian = "egal" }));
        Assert.Equal("Personal", personal.GetProperty("usage").GetString());
        Assert.Equal(JsonValueKind.Null, personal.GetProperty("custodian").ValueKind);

        // Mit zwei Konten kann der Key nicht persönlich werden.
        var several = await op.PostAsJsonAsync($"/api/keys/{_sharedKeyId}/usage", new { usage = "Personal" });
        Assert.Equal("several_accounts", await ErrorCode(several));

        var history = 0;
        await _app.WithDbAsync(async db => history = await db.AuditEntries.CountAsync(a => a.KeyId == _personalKeyId && a.Action == "key.usage_changed"));
        Assert.Equal(3, history);
        Assert.True((await Json(await _owner.GetAsync("/api/audit/verify"))).GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Helpdesk_cannot_change_usage()
    {
        var helpdesk = await _app.LoginAsync("hd@home.example", PlatformRole.Helpdesk);
        var res = await helpdesk.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = "Tresor IT" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Marking_as_breakglass_needs_approval_when_the_tenant_requires_it()
    {
        await SetApproval(true, true);
        var op = await _app.LoginAsync("op@home.example", PlatformRole.Operator);

        var detail = await Json(await op.GetAsync($"/api/keys/{_personalKeyId}"));
        var required = detail.GetProperty("usageChange").GetProperty("approvalRequired");
        Assert.True(required.GetProperty("Breakglass").GetBoolean());
        Assert.False(required.GetProperty("Shared").GetBoolean());

        Assert.Equal("approval_required", await ErrorCode(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = "Tresor IT" })));
        // Geteilt geht ohne Freigabe.
        Assert.Equal("approval_not_needed", await ErrorCode(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage-approvals", new { usage = "Shared", custodian = "X", reason = "test" })));

        var approval = await Json(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage-approvals", new { usage = "Breakglass", custodian = "Tresor IT", reason = "Notfallkonto selbst registriert" }));
        var approvalId = approval.GetProperty("id").GetGuid();
        Assert.Equal("UsageChange", approval.GetProperty("kind").GetString());
        Assert.Equal("Breakglass", approval.GetProperty("usage").GetString());

        Assert.Equal("approval_not_approved", await ErrorCode(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = "Tresor IT", approvalId })));
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync($"/api/approvals/{approvalId}/approve", new { note = "ok" })).StatusCode);
        await Json(await _owner.PostAsJsonAsync($"/api/approvals/{approvalId}/approve", new { note = "passt" }));

        // Freigabe gilt nur für den beantragten Verwahrer und nur für den Antragsteller.
        Assert.Equal("approval_mismatch", await ErrorCode(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = "Jemand anders", approvalId })));
        Assert.Equal("approval_not_yours", await ErrorCode(await _owner.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = "Tresor IT", approvalId })));

        var key = await Json(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Breakglass", custodian = "Tresor IT", approvalId }));
        Assert.Equal("Breakglass", key.GetProperty("usage").GetString());

        // Jetzt greift der Schutz beim Entfernen, und Zurückstufen braucht ebenfalls eine Freigabe.
        detail = await Json(await op.GetAsync($"/api/keys/{_personalKeyId}"));
        Assert.True(detail.GetProperty("removal").GetProperty("required").GetBoolean());
        Assert.True(detail.GetProperty("usageChange").GetProperty("approvalRequired").GetProperty("Personal").GetBoolean());
        Assert.Equal("approval_required", await ErrorCode(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Personal" })));
        // Die verbrauchte Freigabe taugt nicht ein zweites Mal.
        Assert.Equal("approval_not_approved", await ErrorCode(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Personal", approvalId })));

        var back = (await Json(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage-approvals", new { usage = "Personal", reason = "falsch gekennzeichnet" }))).GetProperty("id").GetGuid();
        await Json(await _owner.PostAsJsonAsync($"/api/approvals/{back}/approve", new { note = (string?)null }));
        var personal = await Json(await op.PostAsJsonAsync($"/api/keys/{_personalKeyId}/usage", new { usage = "Personal", approvalId = back }));
        Assert.Equal("Personal", personal.GetProperty("usage").GetString());
    }

    [Fact]
    public async Task Removing_the_breakglass_marking_follows_the_removal_setting()
    {
        // Registrierung ohne Freigabe, Entfernen mit (Standard): Kennzeichnen frei, Zurückstufen nur mit Freigabe.
        await SetApproval(false, true);
        var op = await _app.LoginAsync("op@home.example", PlatformRole.Operator);
        await Json(await op.PostAsJsonAsync($"/api/keys/{_sharedKeyId}/usage", new { usage = "Breakglass", custodian = "Tresor IT" }));
        Assert.Equal("approval_required", await ErrorCode(await op.PostAsJsonAsync($"/api/keys/{_sharedKeyId}/usage", new { usage = "Shared", custodian = "Schichtleitung" })));

        await SetApproval(false, false);
        var shared = await Json(await op.PostAsJsonAsync($"/api/keys/{_sharedKeyId}/usage", new { usage = "Shared", custodian = "Schichtleitung" }));
        Assert.Equal("Shared", shared.GetProperty("usage").GetString());
    }
}
