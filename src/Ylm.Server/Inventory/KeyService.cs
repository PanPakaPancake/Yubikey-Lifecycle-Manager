using Microsoft.EntityFrameworkCore;
using Ylm.Core;
using Ylm.Server.Audit;
using Ylm.Server.Data;
using Ylm.Server.Graph;
using Ylm.Server.Infrastructure;
using Ylm.Contracts.Localization;

namespace Ylm.Server.Inventory;

public sealed class KeyService(YlmDbContext db, IGraphClientFactory graphFactory, AuditService audit)
{
    public static void SetStatus(YubiKey key, KeyStatus to, string? note = null)
    {
        KeyLifecycle.EnsureTransition(key.Status, to);
        key.Status = to;
        key.StatusNote = note;
        key.StatusChangedAt = DateTimeOffset.UtcNow;
        key.UpdatedAt = key.StatusChangedAt;
        if (to != KeyStatus.Locked) key.LockReason = null;
    }

    /// <summary>Deletes the key's passkeys in Entra and marks the registrations as removed.</summary>
    public async Task RemoveEntraRegistrationsAsync(YubiKey key, string reason, AuditActor actor, CancellationToken ct = default)
    {
        var active = key.Registrations.Where(r => r.RemovedAt is null).ToList();
        if (active.Count == 0) return;
        var tenant = await db.Tenants.FirstAsync(t => t.Id == key.TenantId, ct); // keys with registrations always belong to a tenant
        var graph = await graphFactory.ForTenantAsync(tenant.EntraTenantId, ct);
        foreach (var reg in active)
        {
            await graph.DeleteFido2MethodAsync(reg.EntraUserId, reg.EntraMethodId, ct);
            reg.RemovedAt = DateTimeOffset.UtcNow;
            reg.RemovedReason = reason;
            audit.Add(actor, "registration.deleted_in_entra", key.TenantId, key.Id, reg.UserPrincipalName, new { reg.EntraMethodId, reason });
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Sperren (lost/defective): removes the passkeys in Entra so the key can no longer sign in.</summary>
    public async Task LockAsync(YubiKey key, LockReason reason, string? note, AuditActor actor, CancellationToken ct = default)
    {
        KeyLifecycle.EnsureTransition(key.Status, KeyStatus.Locked);
        await RemoveEntraRegistrationsAsync(key, L.F($"Gesperrt: {KeyLifecycle.DisplayName(reason)}"), actor, ct);
        SetStatus(key, KeyStatus.Locked, note);
        key.LockReason = reason;
        audit.Add(actor, AuditActions.KeyLocked, key.TenantId, key.Id, key.SerialNumber?.ToString(), new { reason = reason.ToString(), note });
        await db.SaveChangesAsync(ct);
    }

    public async Task RetireAsync(YubiKey key, string? note, AuditActor actor, bool toPartnerStock = false, CancellationToken ct = default)
    {
        SetStatus(key, KeyStatus.Retired, note);
        audit.Add(actor, AuditActions.KeyRetired, key.TenantId, key.Id, key.SerialNumber?.ToString(), new { note, toPartnerStock });
        if (toPartnerStock) MoveToPartnerStock(key, actor, audit);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Trennt den Key vom Kunden-Tenant und legt ihn ins allgemeine Partnerlager.
    /// Nur ohne aktive Registrierungen (also im Lager oder ausgemustert).
    /// </summary>
    public static void MoveToPartnerStock(YubiKey key, AuditActor actor, AuditService audit)
    {
        if (key.TenantId is null) return;
        if (key.Status is not (KeyStatus.InStock or KeyStatus.Retired) || key.Registrations.Any(r => r.RemovedAt is null))
            throw new DomainException("not_in_stock", L.T("Nur Keys im Lager oder ausgemusterte Keys ohne aktive Registrierung können ins Partnerlager."));
        var from = key.TenantId;
        audit.Add(actor, AuditActions.KeyMovedToPartnerStock, from, key.Id, key.SerialNumber?.ToString(), new { fromTenantId = from });
        key.TenantId = null;
        key.Tenant = null;
        key.ProfileId = null;
        key.UpdatedAt = DateTimeOffset.UtcNow;
    }

    public async Task MoveToPartnerStockAsync(YubiKey key, AuditActor actor, CancellationToken ct = default)
    {
        if (key.SerialNumber is { } serial && await db.Keys.AnyAsync(k => k.Id != key.Id && k.TenantId == null && k.SerialNumber == serial, ct))
            throw ApiException.Conflict("serial_exists", L.F($"Im Partnerlager gibt es bereits einen Key mit der Seriennummer {serial}."));
        MoveToPartnerStock(key, actor, audit);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Weist einen Key aus dem Partnerlager einem Kunden-Tenant zu; dort liegt er dann bereit im Lager.</summary>
    public async Task AssignToTenantAsync(YubiKey key, Guid tenantId, AuditActor actor, CancellationToken ct = default)
    {
        if (key.TenantId is not null) throw ApiException.Conflict("not_partner_stock", L.T("Der Key ist bereits einem Tenant zugeordnet."));
        if (key.Status != KeyStatus.InStock) throw ApiException.Conflict("not_in_stock", L.T("Nur Keys im Lager können einem Tenant zugewiesen werden."));
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId && t.Status == TenantStatus.Active, ct) ?? throw ApiException.NotFound(L.T("Tenant"));
        if (key.SerialNumber is { } serial && await db.Keys.AnyAsync(k => k.TenantId == tenantId && k.SerialNumber == serial, ct))
            throw ApiException.Conflict("serial_exists", L.F($"Im Tenant „{tenant.DisplayName}“ ist die Seriennummer {serial} schon erfasst (evtl. ausgemustert)."));
        key.TenantId = tenantId;
        key.UpdatedAt = DateTimeOffset.UtcNow;
        audit.Add(actor, AuditActions.KeyAssignedToTenant, tenantId, key.Id, key.SerialNumber?.ToString(), new { from = "partner_stock" });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Nacherfassen (planning 5.1): ein selbst registrierter Key (aus dem Entra-Sync, ohne Seriennummer) wird eingesteckt,
    /// der Agent liest Seriennummer und Firmware aus und der Eintrag wird ergänzt. Gibt es die Seriennummer schon
    /// (z. B. im Lager), werden die Registrierungen in diesen Eintrag übernommen.
    /// Ein von Hand nacherfasster Key lässt sich so nachträglich bestätigen: die Seriennummer muss passen,
    /// Firmware und Modell kommen dann vom Key.
    /// </summary>
    public async Task<YubiKey> IdentifyAsync(YubiKey placeholder, Contracts.KeyInfo info, string? custodian, bool ignoreModelMismatch, AuditActor actor, string agentName, CancellationToken ct = default)
    {
        if (placeholder.SerialNumber is not null && !placeholder.IdentifiedManually) throw ApiException.Conflict("already_identified", L.T("Der Key hat schon eine Seriennummer."));
        if (placeholder.TenantId is null) throw ApiException.Conflict("partner_stock", L.T("Nacherfassen gibt es nur für Keys eines Tenants."));
        if (info.SerialNumber is not { } serial) throw ApiException.Conflict("no_serial", L.T("Die Seriennummer des Keys ist nicht lesbar."));
        if (!ignoreModelMismatch && placeholder.AaGuid is { } expected && info.AaGuid is { } actual && expected != actual)
            throw ApiException.Conflict("model_mismatch",
                L.F($"Der eingesteckte Key ({info.Model ?? "unbekanntes Modell"}) ist ein anderes Modell als der Passkey in Entra ({placeholder.Model ?? expected.ToString()}). Wahrscheinlich ist es der falsche Key."));

        if (placeholder.SerialNumber is { } known)
        {
            // Bestätigen eines von Hand nacherfassten Keys.
            if (known != serial)
                throw ApiException.Conflict("serial_mismatch",
                    L.F($"Der eingesteckte Key hat die Seriennummer {serial}, von Hand eingetragen wurde {known}. Bitte den richtigen Key einstecken oder die Eingabe prüfen."));
            var before = new { placeholder.FirmwareVersion, placeholder.Model };
            ApplyDetails(placeholder, Details(info, serial));
            placeholder.UpdatedAt = DateTimeOffset.UtcNow;
            audit.Add(actor, AuditActions.KeyIdentified, placeholder.TenantId, placeholder.Id, serial.ToString(), new
            {
                info.Model, info.FirmwareVersion, agent = agentName, confirmed = true, manualBefore = before,
            });
            await db.SaveChangesAsync(ct);
            return placeholder;
        }

        return await CompleteIdentifyAsync(placeholder, Details(info, serial), custodian, actor, agentName, ct);
    }

    /// <summary>
    /// Manuelles Nacherfassen: Seriennummer, Firmware und Modell werden von Hand eingetragen, ohne Agent und ohne den Key am PC.
    /// Der Eintrag wird als „manuell erfasst“ gekennzeichnet (Firmware unbestätigt), bis ihn jemand per Agent bestätigt.
    /// </summary>
    public async Task<YubiKey> IdentifyManuallyAsync(YubiKey placeholder, int serial, string? firmware, string? model, string? custodian, AuditActor actor, CancellationToken ct = default)
    {
        if (placeholder.SerialNumber is not null) throw ApiException.Conflict("already_identified", L.T("Der Key hat schon eine Seriennummer."));
        if (placeholder.TenantId is null) throw ApiException.Conflict("partner_stock", L.T("Nacherfassen gibt es nur für Keys eines Tenants."));
        if (serial is < MinSerial or > MaxSerial)
            throw ApiException.BadRequest("invalid_serial", L.T("Die Seriennummer muss eine Zahl mit bis zu 8 Stellen sein (aufgedruckt auf dem Key oder in Yubico Authenticator)."));
        if (!FirmwareVersion.TryParse(firmware, out var fw) || fw.Major is < 1 or > 9)
            throw ApiException.BadRequest("invalid_firmware", L.T("Die Firmware bitte im Format 5.7.1 angeben (Hauptversion.Unterversion.Patch)."));
        model = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        if (model is { Length: > 80 }) throw ApiException.BadRequest("invalid_model", L.T("Die Modellbezeichnung ist zu lang (höchstens 80 Zeichen)."));
        var details = new IdentifyDetails(serial, fw.ToString(), model ?? placeholder.Model, null, placeholder.AaGuid,
            model is null ? placeholder.IsFips : model.Contains("FIPS", StringComparison.OrdinalIgnoreCase), Manual: true);
        return await CompleteIdentifyAsync(placeholder, details, custodian, actor, null, ct);
    }

    /// <summary>Kleinste und größte plausible YubiKey-Seriennummer (bis zu 8 Stellen).</summary>
    public const int MinSerial = 1, MaxSerial = 99_999_999;

    private sealed record IdentifyDetails(int Serial, string FirmwareVersion, string? Model, string? FormFactor, Guid? AaGuid, bool IsFips, bool Manual);

    private static IdentifyDetails Details(Contracts.KeyInfo info, int serial) =>
        new(serial, info.FirmwareVersion, info.Model, info.FormFactor, info.AaGuid, info.IsFips, Manual: false);

    private static void ApplyDetails(YubiKey target, IdentifyDetails d)
    {
        target.SerialNumber = d.Serial;
        target.FirmwareVersion = d.FirmwareVersion;
        target.Model = d.Model ?? target.Model;
        target.FormFactor = d.FormFactor ?? (d.Manual ? target.FormFactor : null);
        target.AaGuid = d.AaGuid ?? target.AaGuid;
        target.IsFips = d.IsFips;
        target.IdentifiedManually = d.Manual;
    }

    private async Task<YubiKey> CompleteIdentifyAsync(YubiKey placeholder, IdentifyDetails details, string? custodian, AuditActor actor, string? agentName, CancellationToken ct)
    {
        var serial = details.Serial;
        var active = placeholder.Registrations.Where(r => r.RemovedAt == null).ToList();
        var target = await FindBySerialAsync(serial, ct);
        if (target is not null && target.Id == placeholder.Id) target = null;
        var keepTargetDetails = false;
        if (target is not null)
        {
            if (target.TenantId is { } other && other != placeholder.TenantId)
                throw ApiException.Conflict("other_tenant", L.F($"Key {serial} ist im Inventar des Tenants „{target.Tenant?.DisplayName}“ erfasst."));
            if (target.Status == KeyStatus.Locked)
                throw ApiException.Conflict("locked", L.F($"Key {serial} ist im Inventar als gesperrt erfasst. Bitte zuerst prüfen, ob er wieder genutzt werden darf."));
            if (details.Manual && target.FirmwareVersion is { } known)
            {
                // Vorhandene Angaben (z. B. per Wareneingang ausgelesen) haben Vorrang vor der Handeingabe; sie müssen aber zusammenpassen.
                if (!FirmwareVersion.TryParse(known, out var knownFw) || knownFw.ToString() != details.FirmwareVersion)
                    throw ApiException.Conflict("details_mismatch",
                        L.F($"Key {serial} ist im Inventar schon mit Firmware {known} erfasst, eingetragen wurde {details.FirmwareVersion}. Bitte Seriennummer und Firmware prüfen."));
                keepTargetDetails = true;
            }
            var others = target.Registrations.Where(r => r.RemovedAt == null && active.All(a => a.EntraUserId != r.EntraUserId)).ToList();
            if (others.Count > 0 && target.Usage == KeyUsage.Personal)
            {
                if (string.IsNullOrWhiteSpace(custodian))
                    throw ApiException.Conflict("custodian_required",
                        L.F($"Auf Key {serial} sind schon Konten registriert ({string.Join(", ", others.Select(r => r.UserPrincipalName))}). Er wird damit zum geteilten Key; bitte einen Verwahrer angeben."));
                target.Usage = KeyUsage.Shared;
                target.Custodian = custodian.Trim();
            }
            if (target.TenantId is null)
            {
                target.TenantId = placeholder.TenantId;
                audit.Add(actor, AuditActions.KeyAssignedToTenant, target.TenantId, target.Id, serial.ToString(), new { from = "partner_stock", context = "identify" });
            }
            foreach (var r in placeholder.Registrations) r.KeyId = target.Id;
            target.Tags = Tags.Normalize([.. target.Tags, .. placeholder.Tags]).ToList();
            foreach (var (k, v) in placeholder.CustomFields) target.CustomFields.TryAdd(k, v);
            if (!string.IsNullOrWhiteSpace(placeholder.Notes)) target.Notes = string.IsNullOrWhiteSpace(target.Notes) ? placeholder.Notes : target.Notes + "\n" + placeholder.Notes;
            db.Keys.Remove(placeholder);
        }
        else target = placeholder;

        if (!keepTargetDetails) ApplyDetails(target, details);
        target.IdentifiedAt = DateTimeOffset.UtcNow;
        if (active.Count > 0 && target.Status != KeyStatus.Active) SetStatus(target, KeyStatus.Active);
        target.UpdatedAt = DateTimeOffset.UtcNow;
        audit.Add(actor, AuditActions.KeyIdentified, target.TenantId, target.Id, serial.ToString(), new
        {
            details.Model, details.FirmwareVersion, agent = agentName, manual = details.Manual,
            mergedFrom = target.Id != placeholder.Id ? placeholder.Id : (Guid?)null,
            accounts = active.Select(r => r.UserPrincipalName),
        });
        await db.SaveChangesAsync(ct);
        return target;
    }

    /// <summary>Finds a key by serial across tenants; a serial can only live in one tenant's inventory.</summary>
    public async Task<YubiKey?> FindBySerialAsync(int serial, CancellationToken ct = default) =>
        await db.Keys.Include(k => k.Registrations).Include(k => k.Tenant)
            .Where(k => k.SerialNumber == serial && k.Status != KeyStatus.Retired)
            .OrderByDescending(k => k.UpdatedAt).FirstOrDefaultAsync(ct);

    /// <summary>Fields of a tenant after inheritance: global fields (with the tenant's changes) and the tenant's own fields.</summary>
    public async Task<IReadOnlyList<ResolvedCustomField>> ResolveFieldsAsync(Guid? tenantId, CancellationToken ct = default)
    {
        // Partnerlager (tenantId null): nur die globalen Felder, ohne Tenant-Änderungen.
        var defs = await db.CustomFields.AsNoTracking().Where(f => f.TenantId == null || (tenantId != null && f.TenantId == tenantId)).ToListAsync(ct);
        Dictionary<Guid, CustomFieldOverrideSpec> overrides = tenantId is null
            ? new()
            : await db.CustomFieldOverrides.AsNoTracking().Where(o => o.TenantId == tenantId).ToDictionaryAsync(o => o.FieldId, o => o.ToSpec(), ct);
        return CustomFieldInheritance.Resolve(defs.Where(f => f.TenantId == null).Select(f => f.ToDef()), overrides, defs.Where(f => f.TenantId != null).Select(f => f.ToDef()));
    }

    /// <summary>
    /// Active field specs for several tenants at once (null = partner stock, only global fields), with two queries
    /// instead of two per tenant. Used for the tag chips in the inventory list.
    /// </summary>
    /// <returns>Specs per tenant id; the partner stock is under <see cref="Guid.Empty"/>.</returns>
    public static async Task<Dictionary<Guid, IReadOnlyList<CustomFieldSpec>>> FieldSpecsForAsync(YlmDbContext db, IEnumerable<Guid?> tenantIds, CancellationToken ct = default)
    {
        var ids = tenantIds.Distinct().ToList();
        var real = ids.Where(i => i is not null).Select(i => i!.Value).ToList();
        var defs = await db.CustomFields.AsNoTracking().Where(f => f.TenantId == null || real.Contains(f.TenantId!.Value)).ToListAsync(ct);
        var overrides = await db.CustomFieldOverrides.AsNoTracking().Where(o => real.Contains(o.TenantId)).ToListAsync(ct);
        var global = defs.Where(f => f.TenantId == null).Select(f => f.ToDef()).ToList();
        var result = new Dictionary<Guid, IReadOnlyList<CustomFieldSpec>>();
        foreach (var id in ids)
        {
            var ov = id is null ? new Dictionary<Guid, CustomFieldOverrideSpec>()
                : overrides.Where(o => o.TenantId == id).ToDictionary(o => o.FieldId, o => o.ToSpec());
            var local = id is null ? [] : defs.Where(f => f.TenantId == id).Select(f => f.ToDef());
            result[id ?? Guid.Empty] = CustomFieldInheritance.Resolve(global, ov, local).Where(f => f.IsActive).Select(f => f.Spec).ToList();
        }
        return result;
    }

    /// <summary>Active field specs of a tenant (disabled global fields left out).</summary>
    public async Task<IReadOnlyList<CustomFieldSpec>> FieldSpecsAsync(Guid? tenantId, CancellationToken ct = default) =>
        (await ResolveFieldsAsync(tenantId, ct)).Where(f => f.IsActive).Select(f => f.Spec).ToList();

    /// <param name="existing">Current values of the key. Values of fields that are not active (e.g. disabled for the tenant) are kept.</param>
    public async Task<Dictionary<string, string?>> ValidateFieldsAsync(Guid? tenantId, Dictionary<string, string?>? values,
        IReadOnlyDictionary<string, string?>? existing = null, CancellationToken ct = default)
    {
        var specs = await FieldSpecsAsync(tenantId, ct);
        var v = values ?? [];
        var errors = CustomFieldValidator.Validate(specs, v);
        if (errors.Count > 0) throw ApiException.BadRequest("invalid_fields", string.Join(" ", errors), errors);
        var result = v.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => specs.First(s => s.Key.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)).Key, kv => kv.Value?.Trim());
        foreach (var (key, value) in existing ?? new Dictionary<string, string?>())
            if (!specs.Any(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) && !result.ContainsKey(key)) result[key] = value;
        return result;
    }
}
