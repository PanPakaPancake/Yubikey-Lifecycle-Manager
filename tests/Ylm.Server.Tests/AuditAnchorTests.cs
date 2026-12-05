using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ylm.Core;
using Ylm.Server.Audit;
using Ylm.Server.Data;
using Ylm.Server.Integrations;

namespace Ylm.Server.Tests;

/// <summary>Audit-Log-Anker: Prüfwert der Hash-Kette nach außen (Webhook/Mail) und Prüfung damit.</summary>
public sealed class AuditAnchorTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private HttpClient _owner = null!;

    public async Task InitializeAsync() => _owner = await _app.LoginAsync("owner@home.example", PlatformRole.Owner);

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private async Task<AuditEntry?> AnchorAsync(DateTimeOffset now, int hours = 24)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<YlmDbContext>();
        return await AuditService.AnchorIfDueAsync(db, scope.ServiceProvider.GetRequiredService<AuditService>(), TimeSpan.FromHours(hours), now);
    }

    private async Task<(long Sequence, string Hash)> HeadAsync()
    {
        AuditEntry? head = null;
        await _app.WithDbAsync(async db => head = await db.AuditEntries.AsNoTracking().OrderByDescending(a => a.Sequence).FirstAsync());
        return (head!.Sequence, head.Hash);
    }

    [Fact]
    public async Task Anchor_records_the_head_once_per_interval()
    {
        var head = await HeadAsync();
        var now = DateTimeOffset.UtcNow;
        var anchor = await AnchorAsync(now);
        Assert.NotNull(anchor);
        Assert.Equal(AuditActions.AuditAnchor, anchor!.Action);
        using (var details = JsonDocument.Parse(anchor.Details!))
        {
            Assert.Equal(head.Sequence, details.RootElement.GetProperty("sequence").GetInt64());
            Assert.Equal(head.Hash, details.RootElement.GetProperty("hash").GetString());
        }

        // Nichts Neues seit dem Anker: kein weiterer, auch nach Ablauf des Intervalls.
        Assert.Null(await AnchorAsync(now.AddHours(30)));

        await _app.WithDbAsync(async db =>
        {
            new AuditService(db, new Microsoft.AspNetCore.Http.HttpContextAccessor()).Add(AuditService.System, AuditActions.KeyUpdated, target: "x");
            await db.SaveChangesAsync();
        });
        Assert.Null(await AnchorAsync(now.AddHours(1)));          // zu früh
        Assert.NotNull(await AnchorAsync(now.AddHours(25)));      // fällig
        Assert.Null(await AnchorAsync(now.AddHours(90), hours: 0)); // abgeschaltet
    }

    [Fact]
    public async Task Verify_checks_an_external_anchor()
    {
        var (seq, hash) = await HeadAsync();
        var ok = await _owner.GetFromJsonAsync<JsonElement>($"/api/audit/verify?anchorSequence={seq}&anchorHash={hash.ToUpperInvariant()}");
        Assert.True(ok.GetProperty("valid").GetBoolean());
        Assert.True(ok.GetProperty("anchorValid").GetBoolean());

        var wrong = await _owner.GetFromJsonAsync<JsonElement>($"/api/audit/verify?anchorSequence={seq}&anchorHash={new string('0', 64)}");
        Assert.False(wrong.GetProperty("anchorValid").GetBoolean());
        var missing = await _owner.GetFromJsonAsync<JsonElement>($"/api/audit/verify?anchorSequence=999999&anchorHash={hash}");
        Assert.False(missing.GetProperty("anchorValid").GetBoolean());

        var plain = await _owner.GetFromJsonAsync<JsonElement>("/api/audit/verify");
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("anchorValid").ValueKind);
    }

    [Fact]
    public async Task Anchor_is_delivered_to_webhooks()
    {
        var created = await (await _owner.PostAsJsonAsync("/api/integrations/webhooks",
            new { name = "SIEM", url = "https://hooks.example/ylm", events = new[] { AuditActions.AuditAnchor }, allTenants = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([AuditActions.AuditAnchor], created.GetProperty("webhook").GetProperty("events").EnumerateArray().Select(e => e.GetString()));
        var (seq, hash) = await HeadAsync();
        Assert.NotNull(await AnchorAsync(DateTimeOffset.UtcNow));

        await _app.Services.GetRequiredService<IntegrationJobs>().RunWebhooksAsync(CancellationToken.None);
        Assert.True(_app.Http.Calls.TryDequeue(out var call));
        Assert.Equal(AuditActions.AuditAnchor, call.Headers["X-YLM-Event"]);
        using var payload = JsonDocument.Parse(call.Body);
        Assert.Equal(seq, payload.RootElement.GetProperty("details").GetProperty("sequence").GetInt64());
        Assert.Equal(hash, payload.RootElement.GetProperty("details").GetProperty("hash").GetString());
    }
}
