using Microsoft.EntityFrameworkCore;
using Ylm.Core;
using Ylm.Server.Audit;
using Ylm.Server.Data;
using Ylm.Server.Infrastructure;
using Ylm.Server.Registration;
using Ylm.Server.Security;
using Ylm.Contracts.Localization;

namespace Ylm.Server.Inventory;

/// <summary>
/// Nutzung eines vorhandenen Keys nachträglich ändern: persönlich, geteilt oder Breakglass, in jede Richtung.
/// Gedacht für Keys, die außerhalb des Wizards „Geteilter Key“ registriert wurden (z. B. selbst registriert oder
/// über den Einzel-Wizard), danach gibt es etwa das Notfallblatt. In Entra ändert sich nichts.
/// Vier-Augen: zum Breakglass-Key machen braucht eine Freigabe, wenn der Tenant sie für Breakglass-Registrierungen verlangt;
/// einen aktiven Breakglass-Key zurückstufen braucht eine, wenn der Tenant sie zum Entfernen verlangt (sonst ließe sich der
/// Schutz durch Umkennzeichnen umgehen).
/// </summary>
public static class KeyUsageChange
{
    /// <param name="Custodian">Pflicht bei geteilten und Breakglass-Keys.</param>
    /// <param name="ApprovalId">Vier-Augen-Freigabe, falls nötig (siehe <see cref="NeedsApproval"/>).</param>
    public sealed record ChangeUsageRequest(KeyUsage Usage, string? Custodian, Guid? ApprovalId = null);
    public sealed record CreateUsageApprovalRequest(KeyUsage Usage, string? Custodian, string Reason);

    public static string Label(KeyUsage usage) => usage switch
    {
        KeyUsage.Personal => L.T("Persönlich"),
        KeyUsage.Shared => L.T("Geteilter Key"),
        KeyUsage.Breakglass => L.T("Breakglass"),
        _ => usage.ToString(),
    };

    /// <summary>Braucht der Wechsel zu <paramref name="target"/> eine Vier-Augen-Freigabe?</summary>
    public static bool NeedsApproval(YubiKey key, Tenant? tenant, KeyUsage target) =>
        tenant is not null && key.Usage != target
        && ((target == KeyUsage.Breakglass && tenant.RequireBreakglassApproval) || ApprovalService.RemovalNeedsApproval(key, tenant));

    /// <summary>Prüft, ob der Wechsel erlaubt ist, und gibt den bereinigten Verwahrer zurück (null bei persönlichen Keys).</summary>
    public static string? Validate(YubiKey key, KeyUsage target, string? custodian)
    {
        if (!Enum.IsDefined(target)) throw ApiException.BadRequest("invalid", L.T("Unbekannte Nutzung."));
        if (key.TenantId is null) throw ApiException.Conflict("partner_stock", L.T("Keys im Partnerlager haben keine Nutzung. Bitte den Key zuerst einem Tenant zuweisen."));
        if (key.Status == KeyStatus.Retired) throw ApiException.Conflict("retired", L.T("Ausgemusterte Keys lassen sich nicht mehr ändern."));
        if (key.Usage == target) throw ApiException.Conflict("unchanged", L.F($"Der Key ist bereits als „{Label(target)}“ gekennzeichnet. Den Verwahrer ändern Sie über „Bearbeiten“."));
        if (target == KeyUsage.Personal)
        {
            var accounts = key.Registrations.Count(r => r.RemovedAt == null);
            if (accounts > 1)
                throw ApiException.Conflict("several_accounts", L.F($"Auf dem Key sind {accounts} Konten registriert. Ein persönlicher Key gehört genau einer Person; bitte zuerst überzählige Konten entfernen."));
            return null;
        }
        if (string.IsNullOrWhiteSpace(custodian))
            throw ApiException.BadRequest("custodian_required", target == KeyUsage.Breakglass ? L.T("Bei Breakglass-Keys ist der Verwahrer Pflicht.") : L.T("Bei geteilten Keys ist der Verwahrer Pflicht."));
        return custodian.Trim();
    }

    /// <summary>Offene oder nutzbare Anträge zum Ändern der Nutzung (für die Key-Ansicht).</summary>
    public static async Task<List<RegistrationApproval>> OpenApprovalsAsync(YlmDbContext db, Guid keyId, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.Approvals.AsNoTracking()
            .Where(a => a.KeyId == keyId && a.Kind == ApprovalKind.UsageChange
                && (a.Status == ApprovalStatus.Pending || (a.Status == ApprovalStatus.Approved && a.ValidUntil > now)))
            .OrderByDescending(a => a.RequestedAt).ToListAsync(ct);
    }

    /// <summary>Für die Key-Ansicht: welche Ziele eine Freigabe brauchen, plus offene Anträge.</summary>
    public static async Task<object> DetailAsync(YlmDbContext db, YubiKey key, CancellationToken ct = default) => new
    {
        ApprovalRequired = Enum.GetValues<KeyUsage>().ToDictionary(u => u.ToString(), u => NeedsApproval(key, key.Tenant, u)),
        Approvals = (await OpenApprovalsAsync(db, key.Id, ct)).Select(ApprovalService.ToDto),
    };

    public static void MapKeyUsage(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapPost("/keys/{id:guid}/usage", async (Guid id, ChangeUsageRequest body, CurrentUser cu, YlmDbContext db, AuditService audit) =>
        {
            var key = await db.Keys.Include(k => k.Registrations).Include(k => k.Tenant).FirstOrDefaultAsync(k => k.Id == id) ?? throw ApiException.NotFound(L.T("Key"));
            var user = await cu.RequireKeyAccessAsync(key.TenantId, Permission.RegisterKeys);
            var custodian = Validate(key, body.Usage, body.Custodian);
            RegistrationApproval? approval = null;
            if (NeedsApproval(key, key.Tenant, body.Usage))
            {
                if (body.ApprovalId is null)
                    throw ApiException.Conflict("approval_required", L.F($"„{Label(key.Usage)}“ → „{Label(body.Usage)}“ braucht in diesem Tenant eine Vier-Augen-Freigabe. Bitte zuerst eine Freigabe beantragen; ein zweiter Admin muss sie erteilen."));
                approval = await db.Approvals.FirstOrDefaultAsync(x => x.Id == body.ApprovalId && x.KeyId == key.Id && x.Kind == ApprovalKind.UsageChange)
                    ?? throw ApiException.NotFound(L.T("Freigabe"));
                if (approval.RequestedById != user.Id) throw ApiException.Conflict("approval_not_yours", L.T("Diese Freigabe wurde von einem anderen Admin beantragt."));
                if (approval.Status != ApprovalStatus.Approved) throw ApiException.Conflict("approval_not_approved", L.T("Die Freigabe ist nicht (mehr) erteilt."));
                if (approval.ValidUntil <= DateTimeOffset.UtcNow) throw ApiException.Conflict("approval_expired", L.T("Die Freigabe ist abgelaufen. Bitte neu beantragen."));
                if (approval.Usage != body.Usage || !string.Equals(approval.Custodian ?? "", custodian ?? "", StringComparison.OrdinalIgnoreCase))
                    throw ApiException.Conflict("approval_mismatch", L.F($"Die Freigabe gilt für „{Label(approval.Usage)}“ mit Verwahrer „{approval.Custodian ?? "–"}“, nicht für diese Änderung."));
            }

            var actor = AuditService.User(user);
            var before = new { usage = key.Usage.ToString(), custodian = key.Custodian };
            key.Usage = body.Usage;
            key.Custodian = custodian;
            key.UpdatedAt = DateTimeOffset.UtcNow;
            audit.Add(actor, AuditActions.KeyUsageChanged, key.TenantId, key.Id, key.SerialNumber?.ToString(), new
            {
                before, after = new { usage = key.Usage.ToString(), custodian = key.Custodian },
                accounts = key.Registrations.Where(r => r.RemovedAt == null).Select(r => r.UserPrincipalName), approval = approval?.Id,
            });
            if (approval is not null)
            {
                approval.Status = ApprovalStatus.Used;
                approval.UsedAt = DateTimeOffset.UtcNow;
                audit.Add(actor, AuditActions.ApprovalUsed, approval.TenantId, key.Id, string.Join(", ", approval.UserPrincipalNames), new { approval = approval.Id, usage = approval.Usage.ToString() });
            }
            await db.SaveChangesAsync();
            return Results.Ok(KeyEndpoints.ToDto(key, true));
        });

        // Freigabe zum Ändern der Nutzung beantragen (nur wenn nötig).
        g.MapPost("/keys/{id:guid}/usage-approvals", async (Guid id, CreateUsageApprovalRequest body, CurrentUser cu, YlmDbContext db, AuditService audit) =>
        {
            var key = await db.Keys.Include(k => k.Registrations).Include(k => k.Tenant).FirstOrDefaultAsync(k => k.Id == id) ?? throw ApiException.NotFound(L.T("Key"));
            var user = await cu.RequireKeyAccessAsync(key.TenantId, Permission.RegisterKeys);
            var custodian = Validate(key, body.Usage, body.Custodian);
            if (!NeedsApproval(key, key.Tenant, body.Usage))
                throw ApiException.Conflict("approval_not_needed", L.T("Für diese Änderung ist keine Vier-Augen-Freigabe nötig."));
            if (string.IsNullOrWhiteSpace(body.Reason)) throw ApiException.BadRequest("reason_required", L.T("Bitte einen Grund angeben."));
            var active = key.Registrations.Where(r => r.RemovedAt == null).ToList();
            var a = new RegistrationApproval
            {
                TenantId = key.TenantId!.Value, Kind = ApprovalKind.UsageChange, Usage = body.Usage, KeyId = key.Id,
                EntraUserIds = active.Select(r => r.EntraUserId).ToList(), UserPrincipalNames = active.Select(r => r.UserPrincipalName).ToList(),
                Custodian = custodian, Reason = body.Reason.Trim(), RequestedById = user.Id, RequestedByName = user.DisplayName,
            };
            db.Approvals.Add(a);
            audit.Add(AuditService.User(user), AuditActions.ApprovalRequested, a.TenantId, key.Id, key.SerialNumber?.ToString(),
                new { approval = a.Id, from = key.Usage.ToString(), usage = body.Usage.ToString(), custodian, a.Reason });
            await db.SaveChangesAsync();
            return Results.Ok(ApprovalService.ToDto(a));
        });
    }
}
