using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ylm.Core;
using Ylm.Server.Data;
using Ylm.Server.Graph;
using Ylm.Server.Rollout;

namespace Ylm.Server.Tests;

/// <summary>Bestandsbestätigung per Link (geteilte und Breakglass-Keys) und Tageswerte der Rollout-Übersicht.</summary>
public sealed class CustodyAndRolloutHistoryTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private readonly FakeGraph _graph = new();
    private HttpClient _owner = null!;
    private Guid _tenant, _breakglass, _personal;

    public async Task InitializeAsync()
    {
        _app.Graph.Tenants[_graph.TenantId] = _graph;
        _graph.Users.AddRange([
            new GraphUser("u-key", "anna@contoso.com", "Anna Key", null, "IT", true),
            new GraphUser("u-none", "carla@contoso.com", "Carla Nichts", null, "Vertrieb", true),
        ]);
        _graph.Methods["u-key"] = [new GraphFido2Method("f1", "YubiKey", DateTimeOffset.UtcNow, null, "YubiKey 5 NFC")];
        _owner = await _app.LoginAsync("owner@home.example", PlatformRole.Owner);
        var now = DateTimeOffset.UtcNow;
        await _app.WithDbAsync(async db =>
        {
            var s = await db.Installation.FirstAsync();
            s.SetupCompletedAt = now;
            s.HomeTenantId = Guid.NewGuid();
            var t = new Tenant { EntraTenantId = _graph.TenantId, DisplayName = "Contoso", Status = TenantStatus.Active };
            db.Tenants.Add(t);
            var bg = new YubiKey { TenantId = t.Id, SerialNumber = 4711, Model = "YubiKey 5 NFC", Status = KeyStatus.Active, Usage = KeyUsage.Breakglass, Custodian = "Tresor IT", Source = KeySource.Platform };
            bg.Registrations.Add(new KeyRegistration { TenantId = t.Id, EntraUserId = "u-bg", UserPrincipalName = "bg@contoso.com", EntraMethodId = "m-bg", RegisteredAt = now.AddDays(-200), Source = KeySource.Platform });
            var personal = new YubiKey { TenantId = t.Id, SerialNumber = 4712, Status = KeyStatus.Active, Source = KeySource.Platform };
            db.Keys.AddRange(bg, personal);
            await db.SaveChangesAsync();
            (_tenant, _breakglass, _personal) = (t.Id, bg.Id, personal.Id);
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
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<string> NewLinkTokenAsync()
    {
        var r = await Json(await _owner.PostAsJsonAsync($"/api/keys/{_breakglass}/confirmations", new { sendTo = (string?)null }));
        var url = r.GetProperty("url").GetString()!;
        Assert.StartsWith("https://ylm.test/bestand#", url);
        Assert.False(r.GetProperty("mailed").GetBoolean());
        return url[(url.IndexOf('#') + 1)..];
    }

    [Fact]
    public async Task Custodian_confirms_by_link_without_sign_in()
    {
        var token = await NewLinkTokenAsync();
        var anonymous = _app.Client();
        var info = await Json(await anonymous.GetAsync($"/api/key-confirmations/{token}"));
        Assert.Equal(4711, info.GetProperty("serialNumber").GetInt32());
        Assert.Equal("Breakglass", info.GetProperty("usage").GetString());
        Assert.Equal("Tresor IT", info.GetProperty("custodian").GetString());

        await Json(await anonymous.PostAsJsonAsync($"/api/key-confirmations/{token}", new { present = true, comment = "liegt im Tresor" }));
        Assert.Equal(HttpStatusCode.Conflict, (await anonymous.PostAsJsonAsync($"/api/key-confirmations/{token}", new { present = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/key-confirmations/falsch")).StatusCode);

        await _app.WithDbAsync(async db =>
        {
            Assert.NotNull((await db.Keys.SingleAsync(k => k.Id == _breakglass)).CustodianConfirmedAt);
            var c = await db.KeyConfirmations.SingleAsync();
            Assert.NotEqual(token, c.TokenHash); // nur der Hash liegt in der Datenbank
            Assert.Equal("liegt im Tresor", c.Comment);
            Assert.True(await db.AuditEntries.AnyAsync(a => a.Action == "key.custodian_confirmed" && a.KeyId == _breakglass));
        });
    }

    [Fact]
    public async Task Missing_report_is_audited_and_new_link_replaces_old_one()
    {
        var first = await NewLinkTokenAsync();
        var second = await NewLinkTokenAsync();
        var anonymous = _app.Client();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/key-confirmations/{first}")).StatusCode);
        await Json(await anonymous.PostAsJsonAsync($"/api/key-confirmations/{second}", new { present = false, comment = "Fach leer" }));
        await _app.WithDbAsync(async db =>
        {
            Assert.Null((await db.Keys.SingleAsync(k => k.Id == _breakglass)).CustodianConfirmedAt);
            Assert.True(await db.AuditEntries.AnyAsync(a => a.Action == "key.reported_missing" && a.KeyId == _breakglass));
            // Kein automatisches Sperren: das entscheidet ein Admin.
            Assert.Equal(KeyStatus.Active, (await db.Keys.SingleAsync(k => k.Id == _breakglass)).Status);
        });
    }

    [Fact]
    public async Task Custodian_check_reminder_until_confirmed()
    {
        await Json(await _owner.PatchAsJsonAsync($"/api/tenants/{_tenant}", new { reminders = new { custodianCheck = true, custodianCheckDays = 90 } }));
        var o = await Json(await _owner.GetAsync("/api/reminders"));
        var item = Assert.Single(o.GetProperty("items").EnumerateArray(), i => i.GetProperty("kind").GetString() == "CustodianCheck");
        Assert.Equal(4711, item.GetProperty("serialNumber").GetInt32());
        await _app.WithDbAsync(async db => Assert.True(await db.AuditEntries.AnyAsync(a => a.Action == "reminder.custodian_check")));

        await Json(await _owner.PostAsJsonAsync($"/api/keys/{_breakglass}/custody-confirmed", new { note = "Rundgang" }));
        o = await Json(await _owner.GetAsync("/api/reminders"));
        Assert.DoesNotContain(o.GetProperty("items").EnumerateArray(), i => i.GetProperty("kind").GetString() == "CustodianCheck");
        Assert.Equal(HttpStatusCode.BadRequest, (await _owner.PatchAsJsonAsync($"/api/tenants/{_tenant}", new { reminders = new { custodianCheckDays = 3 } })).StatusCode);
    }

    [Fact]
    public async Task Helpdesk_cannot_create_confirmation_links()
    {
        var helpdesk = await _app.LoginAsync("hd@home.example", PlatformRole.Helpdesk);
        Assert.Equal(HttpStatusCode.Forbidden, (await helpdesk.PostAsJsonAsync($"/api/keys/{_breakglass}/confirmations", new { })).StatusCode);
    }

    [Fact]
    public async Task Daily_rollout_values_are_stored_once_and_exported_as_pdf()
    {
        var now = DateTimeOffset.UtcNow;
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<YlmDbContext>();
            var rollout = scope.ServiceProvider.GetRequiredService<RolloutService>();
            var tenant = await db.Tenants.SingleAsync(t => t.Id == _tenant);
            Assert.True(await RolloutMetrics.CaptureIfDueAsync(db, rollout, tenant, now));
            Assert.False(await RolloutMetrics.CaptureIfDueAsync(db, rollout, tenant, now));
            // Ein älterer Tageswert für den Verlauf.
            db.RolloutMetrics.Add(new RolloutMetric { TenantId = _tenant, Day = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-7), Users = 2, NoMfa = 2, ActiveKeys = 1 });
            await db.SaveChangesAsync();
        }

        var history = (await Json(await _owner.GetAsync($"/api/tenants/{_tenant}/rollout/history?days=30"))).EnumerateArray().ToList();
        Assert.Equal(2, history.Count);
        var today = history[^1];
        Assert.Equal(2, today.GetProperty("users").GetInt32());
        Assert.Equal(1, today.GetProperty("securityKey").GetInt32());
        Assert.Equal(50, today.GetProperty("phishingResistantPercent").GetDouble());
        Assert.Equal(2, today.GetProperty("activeKeys").GetInt32());

        var pdf = await _owner.GetAsync($"/api/tenants/{_tenant}/rollout/report.pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync())[..4]));
    }
}
