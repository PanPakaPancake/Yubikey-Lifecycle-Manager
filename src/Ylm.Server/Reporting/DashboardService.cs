using Microsoft.EntityFrameworkCore;
using Ylm.Core;
using Ylm.Server.Data;

namespace Ylm.Server.Reporting;

public sealed record FirmwareBucket(string Firmware, int Count, IReadOnlyList<string> Advisories, bool Vulnerable);
/// <summary>Keys (aktiv oder im Lager) je Sicherheitshinweis.</summary>
public sealed record AdvisoryCount(string Id, string Title, string Severity, bool AffectsFido, int Keys);
public sealed record MonthBucket(string Month, int Count);

public sealed record Dashboard(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<Guid> TenantIds,
    IReadOnlyDictionary<string, int> ByStatus,
    int InStock,
    int Total,
    int NeedsDetails,
    int? TargetUsers,
    int UsersWithKey,
    double? CoveragePercent,
    IReadOnlyList<MonthBucket> IssuedPerMonth,
    IReadOnlyList<FirmwareBucket> Firmware,
    int VulnerableKeys,
    int ForcePinChangeUnsupported,
    IReadOnlyList<object> Tenants,
    /// <summary>Personen in offenen Stapeln aus Ticketsystem oder Erinnerung, die noch auf ihren Key warten (früher offene ToDos).</summary>
    int OpenRequests = 0,
    int PendingApprovals = 0,
    bool TargetAllUsers = false,
    IReadOnlyList<AdvisoryCount>? Advisories = null,
    IReadOnlyList<ReminderCount>? Reminders = null);

/// <summary>Dashboard per tenant and for the whole organization (planning 7).</summary>
public sealed class DashboardService(YlmDbContext db, ReminderService reminders)
{
    public async Task<Dashboard> BuildAsync(IReadOnlyList<Guid> tenantIds, DateTimeOffset? from = null, CancellationToken ct = default)
    {
        var keys = await db.Keys.AsNoTracking().Where(k => k.TenantId != null && tenantIds.Contains(k.TenantId.Value))
            .Select(k => new { k.TenantId, k.Status, k.FirmwareVersion, k.SerialNumber, k.Model, k.IsFips }).ToListAsync(ct);
        var regs = await db.Registrations.AsNoTracking().Where(r => tenantIds.Contains(r.TenantId))
            .Select(r => new { r.TenantId, r.EntraUserId, r.RegisteredAt, r.RemovedAt, r.Source }).ToListAsync(ct);
        var tenants = await db.Tenants.AsNoTracking().Where(t => tenantIds.Contains(t.Id)).OrderBy(t => t.DisplayName).ToListAsync(ct);
        var openRequests = await Registration.BatchRequestService.OpenPeopleAsync(db, tenantIds, ct);
        var pendingApprovals = await db.Approvals.CountAsync(a => tenantIds.Contains(a.TenantId) && a.Status == ApprovalStatus.Pending, ct);

        var byStatus = Enum.GetValues<KeyStatus>().ToDictionary(s => s.ToString(), s => keys.Count(k => k.Status == s));
        var activeKeys = keys.Where(k => k.Status == KeyStatus.Active).ToList();
        var usersWithKey = regs.Where(r => r.RemovedAt is null).Select(r => (r.TenantId, r.EntraUserId)).Distinct().Count();
        int? targetUsers = tenants.All(t => t.TargetUserCount is null) ? null : tenants.Sum(t => t.TargetUserCount ?? 0);

        var start = from ?? new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-11);
        var months = new List<MonthBucket>();
        for (var mth = new DateTimeOffset(start.Year, start.Month, 1, 0, 0, 0, TimeSpan.Zero); mth <= DateTimeOffset.UtcNow; mth = mth.AddMonths(1))
        {
            var next = mth.AddMonths(1);
            months.Add(new MonthBucket(mth.ToString("yyyy-MM"),
                regs.Count(r => r.Source == KeySource.Platform && r.RegisteredAt >= mth && r.RegisteredAt < next)));
        }

        // Hinweise pro Key, weil sie je nach Modell (Bio, FIPS, NFC …) für dieselbe Firmware verschieden ausfallen.
        var current = keys.Where(k => k.Status is KeyStatus.Active or KeyStatus.InStock && k.FirmwareVersion != null)
            .Select(k => (k.FirmwareVersion, Advisories: FirmwareAdvisories.For(k.FirmwareVersion, k.Model, k.IsFips))).ToList();
        var firmware = current.GroupBy(k => k.FirmwareVersion!)
            .Select(gr =>
            {
                var adv = gr.SelectMany(k => k.Advisories).DistinctBy(a => a.Id).ToList();
                return new FirmwareBucket(gr.Key, gr.Count(), adv.Select(a => a.Id).ToList(), adv.Any(a => a.AffectsFido));
            })
            .OrderByDescending(f => FirmwareVersion.TryParse(f.Firmware, out var v) ? v : default).ToList();
        var vulnerable = current.Count(k => k.Advisories.Any(a => a.AffectsFido));
        var advisoryCounts = FirmwareAdvisories.Known
            .Select(a => new AdvisoryCount(a.Id, a.Title, a.Severity, a.AffectsFido, current.Count(k => k.Advisories.Contains(a))))
            .Where(a => a.Keys > 0).ToList();

        // Nur eingeschaltete Erinnerungen; null, wenn kein Tenant sie nutzt (dann zeigt die Übersicht nichts dazu).
        var reminderCounts = tenants.Any(t => t.AnyReminderEnabled) ? (await reminders.BuildAsync(tenantIds, ct: ct)).Counts : null;

        var forceUnsupported = activeKeys.Count(k => FirmwareVersion.TryParse(k.FirmwareVersion, out var v) && v < FirmwareVersion.ForcePinChangeMinimum);

        return new Dashboard(
            DateTimeOffset.UtcNow,
            tenantIds,
            byStatus,
            byStatus[KeyStatus.InStock.ToString()],
            keys.Count,
            keys.Count(k => k.SerialNumber is null && k.Status == KeyStatus.Active),
            targetUsers,
            usersWithKey,
            targetUsers is > 0 ? Math.Round(100.0 * Math.Min(usersWithKey, targetUsers.Value) / targetUsers.Value, 1) : null,
            months,
            firmware,
            vulnerable,
            forceUnsupported,
            tenants.Select(t => (object)new
            {
                t.Id, t.DisplayName, t.LastSyncAt, t.LastSyncSucceeded, t.TargetUserCount,
                Active = keys.Count(k => k.TenantId == t.Id && k.Status == KeyStatus.Active),
                InStock = keys.Count(k => k.TenantId == t.Id && k.Status == KeyStatus.InStock),
                UsersWithKey = regs.Where(r => r.TenantId == t.Id && r.RemovedAt == null).Select(r => r.EntraUserId).Distinct().Count(),
                ChecksFailed = Tenants.TenantCheckService.ReadChecks(t).Count(c => c.Status == CheckStatus.Failed),
            }).ToList(),
            openRequests,
            pendingApprovals,
            // No include groups anywhere: the target audience is every enabled member account.
            tenants.Count > 0 && tenants.All(t => t.TargetIncludeGroups.Count == 0),
            advisoryCounts,
            reminderCounts);
    }
}
