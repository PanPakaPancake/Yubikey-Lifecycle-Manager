using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ylm.Server.Agents;
using Ylm.Server.Data;
using Ylm.Server.Infrastructure;
using Ylm.Server.Updates;

namespace Ylm.Server.Operations;

/// <summary>
/// Betriebs-Endpunkte für Container-Healthcheck, Updater und Monitoring.
/// /healthz   ohne Anmeldung: 200 mit Version, wenn die Datenbank erreichbar ist, sonst 503.
/// /metrics   Prometheus-Textformat, nur mit Ylm__MetricsToken (sonst 404).
/// </summary>
public static class OperationsEndpoints
{
    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow;

    public static void MapOperations(this WebApplication app)
    {
        app.MapGet("/healthz", async (YlmDbContext db, CancellationToken ct) =>
        {
            var dbOk = await DatabaseReachableAsync(db, ct);
            var body = new { status = dbOk ? "ok" : "degraded", version = UpdateService.CurrentVersion, database = dbOk ? "ok" : "unreachable" };
            return dbOk ? Results.Ok(body) : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous();

        app.MapGet("/metrics", async (HttpContext http, YlmDbContext db, AgentRegistry agents, IOptions<YlmOptions> options, CancellationToken ct) =>
        {
            var token = options.Value.MetricsToken;
            if (string.IsNullOrWhiteSpace(token)) return Results.NotFound();
            if (!TokenMatches(http.Request.Headers.Authorization.ToString(), token)) return Results.Unauthorized();
            return Results.Text(await RenderAsync(db, agents, ct), "text/plain; version=0.0.4; charset=utf-8");
        }).AllowAnonymous();
    }

    public static bool TokenMatches(string header, string token)
    {
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        var given = Encoding.UTF8.GetBytes(header[7..].Trim());
        var expected = Encoding.UTF8.GetBytes(token.Trim());
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }

    private static async Task<bool> DatabaseReachableAsync(YlmDbContext db, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            return await db.Database.CanConnectAsync(cts.Token);
        }
        catch (Exception) { return false; }
    }

    public static async Task<string> RenderAsync(YlmDbContext db, AgentRegistry agents, CancellationToken ct)
    {
        var sb = new StringBuilder();
        void Metric(string name, string help, string type, IEnumerable<(string Labels, double Value)> values)
        {
            sb.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
            sb.Append("# TYPE ").Append(name).Append(' ').Append(type).Append('\n');
            foreach (var (labels, value) in values)
                sb.Append(name).Append(labels.Length > 0 ? "{" + labels + "}" : "").Append(' ').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        static string Label(string key, string value) => $"{key}=\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

        var dbOk = await DatabaseReachableAsync(db, ct);
        Metric("ylm_info", "Version der Plattform.", "gauge", [(Label("version", UpdateService.CurrentVersion), 1)]);
        Metric("ylm_up_database", "1, wenn die Datenbank erreichbar ist.", "gauge", [("", dbOk ? 1 : 0)]);
        Metric("ylm_process_start_time_seconds", "Startzeit des Servers (Unix-Zeit).", "gauge", [("", Started.ToUnixTimeSeconds())]);
        Metric("ylm_process_working_set_bytes", "Arbeitsspeicher des Servers.", "gauge", [("", Process.GetCurrentProcess().WorkingSet64)]);
        Metric("ylm_agents_connected", "Gerade verbundene Agents.", "gauge", [("", agents.Count)]);
        if (!dbOk) return sb.ToString();

        var now = DateTimeOffset.UtcNow;
        var tenants = await db.Tenants.AsNoTracking().Where(t => t.Status != TenantStatus.Offboarded)
            .Select(t => new { t.Id, t.LastSyncAt, t.LastSyncSucceeded }).ToListAsync(ct);
        Metric("ylm_tenants", "Angebundene Tenants (ohne abgemeldete).", "gauge", [("", tenants.Count)]);
        Metric("ylm_tenants_sync_failed", "Tenants, deren letzter Entra-Sync fehlgeschlagen ist.", "gauge",
            [("", tenants.Count(t => t.LastSyncSucceeded == false))]);
        Metric("ylm_tenant_last_sync_age_seconds", "Sekunden seit dem letzten Entra-Sync (größter Wert über alle Tenants).", "gauge",
            [("", tenants.Where(t => t.LastSyncAt != null).Select(t => (now - t.LastSyncAt!.Value).TotalSeconds).DefaultIfEmpty(0).Max())]);

        var keys = await db.Keys.AsNoTracking().GroupBy(k => k.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        Metric("ylm_keys", "YubiKeys im Inventar nach Status.", "gauge", keys.Select(k => (Label("status", k.Key.ToString()), (double)k.Count)));

        var deliveries = await db.WebhookDeliveries.AsNoTracking().Where(d => d.Status != DeliveryStatus.Delivered)
            .GroupBy(d => d.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        Metric("ylm_webhook_deliveries", "Webhook-Zustellungen, die noch ausstehen oder endgültig fehlgeschlagen sind.", "gauge",
            [(Label("status", "pending"), deliveries.Where(d => d.Key == DeliveryStatus.Pending).Sum(d => d.Count)),
             (Label("status", "failed"), deliveries.Where(d => d.Key == DeliveryStatus.Failed).Sum(d => d.Count))]);
        return sb.ToString();
    }
}
