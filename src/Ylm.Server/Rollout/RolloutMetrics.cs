using Microsoft.EntityFrameworkCore;
using Ylm.Contracts.Localization;
using Ylm.Core;
using Ylm.Server.Audit;
using Ylm.Server.Data;
using Ylm.Server.Infrastructure;
using Ylm.Server.Pdf;
using Ylm.Server.Security;
using Ylm.Server.Setup;

namespace Ylm.Server.Rollout;

/// <summary>
/// Tageswerte der Rollout-Übersicht je Tenant: einmal am Tag gespeichert, damit sich der Fortschritt als Verlauf zeigen
/// und als PDF-Nachweis (z. B. für Audits oder die Geschäftsführung) ausgeben lässt.
/// Gezählt werden aktive Mitglieder ohne Gäste; ist eine Zielgruppe festgelegt, nur diese.
/// </summary>
public static class RolloutMetrics
{
    public const int MaxDays = 730;

    public static RolloutMetric Count(Guid tenantId, DateOnly day, RolloutSnapshot s, int activeKeys)
    {
        var users = RolloutService.Apply(s, new RolloutFilter(null, IncludeGuests: false, IncludeDisabled: false, OnlyTarget: s.TargetDefined)).ToList();
        var stages = RolloutService.CountStages(users);
        return new RolloutMetric
        {
            TenantId = tenantId, Day = day, Users = users.Count,
            SecurityKey = stages[nameof(RolloutStage.SecurityKey)], OtherPasskey = stages[nameof(RolloutStage.OtherPasskey)],
            ClassicMfa = stages[nameof(RolloutStage.ClassicMfa)], NoMfa = stages[nameof(RolloutStage.NoMfa)],
            ActiveKeys = activeKeys, TargetDefined = s.TargetDefined,
        };
    }

    /// <summary>Speichert den Tageswert, falls es für heute (UTC) noch keinen gibt. Gibt true zurück, wenn ein Wert neu angelegt wurde.</summary>
    public static async Task<bool> CaptureIfDueAsync(YlmDbContext db, RolloutService rollout, Tenant tenant, DateTimeOffset now, CancellationToken ct = default)
    {
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        if (await db.RolloutMetrics.AnyAsync(m => m.TenantId == tenant.Id && m.Day == day, ct)) return false;
        var snapshot = await rollout.GetAsync(tenant, false, ct);
        var activeKeys = await db.Keys.CountAsync(k => k.TenantId == tenant.Id && k.Status == KeyStatus.Active, ct);
        db.RolloutMetrics.Add(Count(tenant.Id, day, snapshot, activeKeys));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Zwei Instanzen gleichzeitig: der eindeutige Index (Tenant, Tag) hat gewonnen.
            db.ChangeTracker.Clear();
            return false;
        }
        return true;
    }

    public static object ToDto(RolloutMetric m) => new
    {
        Day = m.Day.ToString("yyyy-MM-dd"), m.Users, m.SecurityKey, m.OtherPasskey, m.ClassicMfa, m.NoMfa, m.ActiveKeys, m.TargetDefined,
        PhishingResistantPercent = Percent(m.SecurityKey + m.OtherPasskey, m.Users),
        SecurityKeyPercent = Percent(m.SecurityKey, m.Users),
    };

    public static double? Percent(int part, int total) => total == 0 ? null : Math.Round(100.0 * part / total, 1);

    public static void MapRolloutHistory(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/tenants/{id:guid}/rollout").RequireAuthorization();

        g.MapGet("/history", async (Guid id, int? days, CurrentUser cu, YlmDbContext db, CancellationToken ct) =>
        {
            await cu.RequireTenantAsync(id, Permission.ReadReports);
            var from = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-Math.Clamp(days ?? 365, 1, MaxDays));
            var list = await db.RolloutMetrics.AsNoTracking().Where(m => m.TenantId == id && m.Day >= from).OrderBy(m => m.Day).ToListAsync(ct);
            return Results.Ok(list.Select(ToDto));
        });

        g.MapGet("/report.pdf", async (Guid id, int? days, CurrentUser cu, YlmDbContext db, RolloutService rollout, BrandingService branding, AuditService audit, CancellationToken ct) =>
        {
            var user = await cu.RequireTenantAsync(id, Permission.ReadReports);
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id && t.Status == TenantStatus.Active, ct) ?? throw ApiException.NotFound(L.T("Tenant"));
            var span = Math.Clamp(days ?? 365, 1, MaxDays);
            var from = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-span);
            var history = await db.RolloutMetrics.AsNoTracking().Where(m => m.TenantId == id && m.Day >= from).OrderBy(m => m.Day).ToListAsync(ct);
            // Aktueller Stand live aus Entra (wie auf der Seite), damit der Nachweis nicht einen Tag hinterherhinkt.
            var snapshot = await rollout.GetAsync(tenant, false, ct);
            var activeKeys = await db.Keys.CountAsync(k => k.TenantId == id && k.Status == KeyStatus.Active, ct);
            var current = Count(id, DateOnly.FromDateTime(snapshot.GeneratedAt.UtcDateTime), snapshot, activeKeys);
            var org = (await db.Installation.AsNoTracking().FirstAsync(ct)).OrganizationName;
            var brand = await branding.ResolveAsync(id);
            byte[] pdf;
            using (Theme.Use(brand)) pdf = RolloutPdf.Create(brand.CompanyName ?? org, tenant.DisplayName, current, snapshot.GeneratedAt, snapshot.FromReport, history);
            await audit.WriteAsync(AuditService.User(user), AuditActions.ExportCreated, id, details: new { kind = "rollout.pdf", days = span });
            return Results.File(pdf, "application/pdf", $"rollout-nachweis-{DateTime.Today:yyyy-MM-dd}.pdf");
        });
    }
}
