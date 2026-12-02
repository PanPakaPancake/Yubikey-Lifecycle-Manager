using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Ylm.Core;
using Ylm.Server.Audit;
using Ylm.Server.Data;
using Ylm.Server.Graph;
using Ylm.Server.Infrastructure;
using Ylm.Server.PublicApi;
using Ylm.Contracts.Localization;

namespace Ylm.Server.Registration;

/// <summary>One person a request should give a key to.</summary>
public sealed record RequestPerson(string UserRef, Guid? ProfileId, int? ExpectedSerialNumber);

/// <summary>What a request batch says about itself (ticket, due date, origin).</summary>
public sealed record RequestSpec(string? Name, string Source, string? TicketId, string? TicketUrl, string? Note, DateOnly? DueDate, Guid? DefaultProfileId, Guid? ApiKeyId,
    bool ReuseBySource = false);

/// <summary>
/// Anfragen (ersetzt die frühere ToDo-Liste): Ein Ticketsystem (API) oder eine Erinnerung meldet Personen, die einen Key bekommen sollen.
/// Daraus entsteht ein Stapel (<see cref="RegistrationBatch.IsRequest"/>), der wie jeder andere Stapel am Agent abgearbeitet wird.
/// Bekommt eine Person ihren Key auf anderem Weg (Einzel-Wizard, geteilter Key), ist sie in der Anfrage automatisch erledigt.
/// </summary>
public static class BatchRequestService
{
    /// <summary>Profile for a request without an explicit profile: tenant default, then global default, then any profile.</summary>
    public static async Task<Guid?> DefaultProfileIdAsync(YlmDbContext db, Guid tenantId, CancellationToken ct = default) =>
        await db.Profiles.Where(p => p.TenantId == tenantId || p.TenantId == null)
            .OrderByDescending(p => p.IsDefault).ThenBy(p => p.TenantId == null).ThenBy(p => p.CreatedAt)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);

    /// <summary>People still waiting for a key in open request batches (ticket system or reminder).</summary>
    public static Task<int> OpenPeopleAsync(YlmDbContext db, IReadOnlyCollection<Guid> tenantIds, CancellationToken ct = default) =>
        db.BatchItems.CountAsync(i => (i.Status == BatchItemStatus.Pending || i.Status == BatchItemStatus.Failed || i.Status == BatchItemStatus.Running)
            && db.Batches.Any(b => b.Id == i.BatchId && b.IsRequest && b.Status == BatchStatus.Open && tenantIds.Contains(b.TenantId)), ct);

    public static string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

    /// <summary>Resolves a profile given by name or id (tenant profiles win over global ones with the same name).</summary>
    public static async Task<Guid?> ResolveProfileAsync(YlmDbContext db, Guid tenantId, string? profile, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profile)) return null;
        var name = profile.Trim();
        return await db.Profiles.Where(x => (x.TenantId == tenantId || x.TenantId == null) && (x.Name.ToLower() == name.ToLower() || x.Id.ToString() == name))
            .OrderBy(x => x.TenantId == null).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct)
            ?? throw ApiException.BadRequest("invalid_profile", L.F($"Das Profil „{name}“ gibt es in diesem Tenant nicht."));
    }

    /// <summary>
    /// Creates a request batch, or adds the people to the open request batch of the same ticket (or the same source, for reminders).
    /// People already in that batch are not added twice. Returns the batch, the items of the given people and whether the batch is new.
    /// </summary>
    public static async Task<(RegistrationBatch Batch, List<RegistrationBatchItem> Items, bool Created)> AddAsync(
        YlmDbContext db, IGraphClientFactory graphs, AuditService audit, AuditActor actor, Guid tenantId, RequestSpec spec, IReadOnlyList<RequestPerson> people,
        CancellationToken ct = default)
    {
        if (people.Count == 0) throw ApiException.BadRequest("no_people", L.T("Bitte mindestens eine Person angeben."));
        if (people.Count > BatchService.MaxItems) throw ApiException.BadRequest("too_many", L.F($"Ein Stapel kann höchstens {BatchService.MaxItems} Personen enthalten."));
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId && t.Status == TenantStatus.Active, ct) ?? throw ApiException.NotFound(L.T("Tenant"));
        var ticketUrl = Clean(spec.TicketUrl, 2000);
        if (ticketUrl is not null && !(Uri.TryCreate(ticketUrl, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)))
            throw ApiException.BadRequest("invalid_ticket_url", L.T("Die Ticket-URL muss mit http:// oder https:// beginnen."));
        var profileIds = people.Where(p => p.ProfileId is not null).Select(p => p.ProfileId!.Value).Append(spec.DefaultProfileId ?? Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
        if (await db.Profiles.CountAsync(p => profileIds.Contains(p.Id) && (p.TenantId == tenantId || p.TenantId == null), ct) != profileIds.Count)
            throw ApiException.BadRequest("invalid_profile", L.T("Das Profil gibt es in diesem Tenant nicht."));

        // Personen in Entra auflösen.
        var graph = await graphs.ForTenantAsync(tenant.EntraTenantId, ct);
        var resolved = new List<(GraphUser User, RequestPerson Person)>();
        var missing = new List<string>();
        foreach (var p in people)
        {
            GraphUser? user = null;
            try { user = await graph.GetUserAsync(p.UserRef.Trim(), ct); }
            catch (GraphException e) when (e.StatusCode is 400 or 404) { }
            if (user is null) missing.Add(p.UserRef);
            else if (resolved.All(r => r.User.Id != user.Id)) resolved.Add((user, p));
        }
        if (missing.Count > 0)
            throw new ApiException(422, "user_not_found", missing.Count == 1
                ? L.F($"Die Person „{missing[0]}“ gibt es im Tenant „{tenant.DisplayName}“ nicht.")
                : L.F($"Diese Personen gibt es im Tenant „{tenant.DisplayName}“ nicht: {string.Join(", ", missing)}."), new { missing });
        return await AddResolvedAsync(db, graph, audit, actor, tenantId, spec, resolved, ct);
    }

    /// <summary>Like <see cref="AddAsync"/> for people already read from Entra (e.g. by the reminders). <paramref name="graph"/> is used for group profiles only.</summary>
    public static async Task<(RegistrationBatch Batch, List<RegistrationBatchItem> Items, bool Created)> AddResolvedAsync(
        YlmDbContext db, IGraphClient? graph, AuditService audit, AuditActor actor, Guid tenantId, RequestSpec spec, IReadOnlyList<(GraphUser User, RequestPerson Person)> resolved,
        CancellationToken ct = default)
    {
        if (resolved.Count == 0) throw ApiException.BadRequest("no_people", L.T("Bitte mindestens eine Person angeben."));
        var ticketUrl = Clean(spec.TicketUrl, 2000);

        var ticketId = Clean(spec.TicketId, 200);
        var source = Clean(spec.Source, 200) ?? "API";
        var batch = ticketId is not null
            ? await db.Batches.Include(b => b.Items).FirstOrDefaultAsync(b => b.TenantId == tenantId && b.IsRequest && b.Status == BatchStatus.Open && b.TicketId == ticketId, ct)
            : spec.ReuseBySource
                ? await db.Batches.Include(b => b.Items).FirstOrDefaultAsync(b => b.TenantId == tenantId && b.IsRequest && b.Status == BatchStatus.Open && b.TicketId == null && b.Source == source, ct)
                : null;
        var created = batch is null;
        if (batch is null)
        {
            var defaultProfile = spec.DefaultProfileId ?? await DefaultProfileIdAsync(db, tenantId, ct)
                ?? throw ApiException.Conflict("no_profile", L.T("Für diesen Tenant gibt es noch kein Registrierungsprofil. Bitte zuerst ein Profil anlegen."));
            var first = resolved[0].User;
            batch = new RegistrationBatch
            {
                TenantId = tenantId,
                Name = Clean(spec.Name, 200)
                    ?? (ticketId is not null ? L.F($"Ticket {ticketId}")
                    : resolved.Count == 1 ? L.F($"Anfrage: {first.DisplayName ?? first.UserPrincipalName}")
                    : L.F($"Anfrage vom {DateTime.Now:dd.MM.yyyy HH:mm}")),
                Source = source,
                DefaultProfileId = defaultProfile,
                IsRequest = true,
                TicketId = ticketId,
                TicketUrl = ticketUrl,
                Note = Clean(spec.Note, 2000),
                DueDate = spec.DueDate,
                ApiKeyId = spec.ApiKeyId,
                CreatedByName = actor.Name,
            };
            db.Batches.Add(batch);
        }
        else if (batch.Items.Count + resolved.Count(r => batch.Items.All(i => i.EntraUserId != r.User.Id)) > BatchService.MaxItems)
            throw ApiException.BadRequest("too_many", L.F($"Ein Stapel kann höchstens {BatchService.MaxItems} Personen enthalten."));
        else
        {
            // Neue Angaben aus dem Ticket ergänzen, ohne vorhandene zu überschreiben.
            batch.TicketUrl ??= ticketUrl;
            batch.Note ??= Clean(spec.Note, 2000);
            batch.DueDate ??= spec.DueDate;
        }

        var groupProfiles = await db.GroupProfiles.AsNoTracking().Where(a => a.TenantId == tenantId).OrderBy(a => a.Priority).ToListAsync(ct);
        var serials = batch.Items.Where(i => i.ExpectedSerialNumber is not null && i.Status != BatchItemStatus.Skipped).Select(i => i.ExpectedSerialNumber!.Value).ToHashSet();
        var pos = batch.Items.Count == 0 ? 0 : batch.Items.Max(i => i.Position) + 1;
        var items = new List<RegistrationBatchItem>();
        var added = new List<RegistrationBatchItem>();
        foreach (var (user, p) in resolved)
        {
            var existing = batch.Items.FirstOrDefault(i => i.EntraUserId == user.Id);
            if (existing is not null)
            {
                // Erneut gemeldet: zurückgezogene Person wieder einreihen.
                if (existing.Status == BatchItemStatus.Skipped)
                {
                    existing.Status = BatchItemStatus.Pending;
                    existing.Note = null;
                    added.Add(existing);
                }
                items.Add(existing);
                continue;
            }
            var serial = p.ExpectedSerialNumber is { } s && s > 0 && serials.Add(s) ? s : (int?)null;
            Guid? profileId = p.ProfileId ?? (!created && spec.DefaultProfileId is { } d && d != batch.DefaultProfileId ? (Guid?)d : null);
            string? groupName = profileId is null ? null : "API";
            if (profileId is null && groupProfiles.Count > 0 && graph is not null)
            {
                try
                {
                    var member = await graph.CheckMemberGroupsAsync(user.Id, groupProfiles.Select(a => a.GroupId).ToList(), ct);
                    if (groupProfiles.FirstOrDefault(a => member.Contains(a.GroupId)) is { } match) { profileId = match.ProfileId; groupName = match.GroupName; }
                }
                catch (Exception) { /* kein Vorschlag */ }
            }
            var item = new RegistrationBatchItem
            {
                BatchId = batch.Id, Position = pos++, EntraUserId = user.Id, UserPrincipalName = user.UserPrincipalName, UserDisplayName = user.DisplayName,
                Department = user.Department, ProfileId = profileId, ProfileGroupName = groupName, ExpectedSerialNumber = serial,
            };
            if (created) batch.Items.Add(item); else db.BatchItems.Add(item);
            items.Add(item);
            added.Add(item);
        }
        if (added.Count > 0 && !created)
        {
            batch.Status = BatchStatus.Open;
            batch.CompletedAt = null;
        }
        if (added.Count > 0)
            audit.Add(actor, AuditActions.BatchRequestCreated, tenantId, target: added.Count == 1 ? added[0].UserPrincipalName : batch.Name, details: new
            {
                batch = batch.Id, batchName = batch.Name, ticketId = batch.TicketId, ticketUrl = batch.TicketUrl, source = batch.Source, dueDate = batch.DueDate, newBatch = created,
                people = added.Take(50).Select(i => new { item = i.Id, userPrincipalName = i.UserPrincipalName }),
            });
        await db.SaveChangesAsync(ct);
        return (batch, items, created);
    }

    /// <summary>
    /// Marks open people of request batches as done once they got a key on another way (Einzel-Wizard, geteilter Key).
    /// Called by every registration flow before saving. Items running in a batch right now are left to the batch.
    /// </summary>
    public static async Task CompleteForUserAsync(YlmDbContext db, AuditService audit, Guid tenantId, string entraUserId, Guid keyId, int? serial, AuditActor actor, CancellationToken ct = default)
    {
        var batches = await db.Batches.Include(b => b.Items)
            .Where(b => b.TenantId == tenantId && b.IsRequest && b.Status == BatchStatus.Open
                && b.Items.Any(i => i.EntraUserId == entraUserId && (i.Status == BatchItemStatus.Pending || i.Status == BatchItemStatus.Failed)))
            .ToListAsync(ct);
        foreach (var batch in batches)
        {
            foreach (var item in batch.Items.Where(i => i.EntraUserId == entraUserId && i.Status is BatchItemStatus.Pending or BatchItemStatus.Failed))
            {
                item.Status = BatchItemStatus.Done;
                item.KeyId = keyId;
                item.SerialNumber = serial;
                item.CompletedAt = DateTimeOffset.UtcNow;
                item.CompletedByName = actor.Name;
                item.Error = null;
                item.ErrorCode = null;
                item.Note = L.T("Key außerhalb des Stapels registriert.");
                audit.Add(actor, AuditActions.BatchRequestCompleted, tenantId, keyId, item.UserPrincipalName, new
                {
                    batch = batch.Id, batchName = batch.Name, item = item.Id, ticketId = batch.TicketId, ticketUrl = batch.TicketUrl, serialNumber = serial, automatic = true,
                });
            }
            if (!batch.Items.Any(i => i.Status is BatchItemStatus.Pending or BatchItemStatus.Running or BatchItemStatus.Failed))
            {
                batch.Status = BatchStatus.Completed;
                batch.CompletedAt = DateTimeOffset.UtcNow;
                audit.Add(actor, AuditActions.BatchCompleted, tenantId, target: batch.Name, details: new { batch = batch.Id, ticketId = batch.TicketId, counts = BatchService.Counts(batch.Items) });
            }
        }
    }

    /// <summary>Withdraws an open person of a batch (ticket cancelled). The person stays in the list as skipped with the reason.</summary>
    public static async Task WithdrawAsync(YlmDbContext db, AuditService audit, AuditActor actor, RegistrationBatch batch, RegistrationBatchItem item, string? reason, CancellationToken ct = default)
    {
        if (item.Status is not (BatchItemStatus.Pending or BatchItemStatus.Failed))
            throw ApiException.Conflict("closed", item.Status == BatchItemStatus.Running
                ? L.T("Für diese Person läuft gerade die Registrierung.")
                : L.T("Die Person ist im Stapel bereits erledigt."));
        item.Status = BatchItemStatus.Skipped;
        item.Note = Clean(reason, 500);
        item.CompletedAt = DateTimeOffset.UtcNow;
        item.CompletedByName = actor.Name;
        audit.Add(actor, AuditActions.BatchRequestCancelled, batch.TenantId, target: item.UserPrincipalName, details: new
        {
            batch = batch.Id, batchName = batch.Name, item = item.Id, ticketId = batch.TicketId, ticketUrl = batch.TicketUrl, reason = item.Note,
        });
        await db.SaveChangesAsync(ct);
        await BatchService.CompleteIfFinishedAsync(db, audit, batch.Id, actor, ct);
    }

    // ---------- Öffentliche API ----------

    public sealed record ApiBatchPerson(string Id, string UserPrincipalName, string? UserDisplayName, string Status, string? Profile, int? ExpectedSerialNumber,
        string? KeySerialNumber, DateTimeOffset? CompletedAt, string? CompletedBy, string? Note);

    public sealed record ApiBatch(string Id, string TenantId, string? Tenant, string Name, string Status, bool IsRequest, string? Source, string? TicketId, string? TicketUrl,
        string? Note, DateOnly? DueDate, string? Profile, DateTimeOffset CreatedAt, string? CreatedBy, DateTimeOffset? CompletedAt, IReadOnlyList<ApiBatchPerson> People);

    /// <param name="UserPrincipalName">UPN (oder Objekt-ID) der Person in Entra ID.</param>
    /// <param name="Profile">Profil nur für diese Person (Name oder ID); sonst gilt das Profil des Stapels oder ein Gruppenprofil.</param>
    /// <param name="SerialNumber">Optional fester Key (Seriennummer) für diese Person.</param>
    public sealed record ApiCreateBatchPerson(string UserPrincipalName, string? Profile = null, int? SerialNumber = null);

    /// <param name="Tenant">ID der Plattform, Entra-Tenant-ID oder Standard-Domain. Bei Schlüsseln für genau einen Tenant optional.</param>
    /// <param name="Name">Name des Stapels; ohne Angabe „Ticket &lt;ticketId&gt;“.</param>
    /// <param name="Profile">Standardprofil des Stapels (Name oder ID); ohne Angabe das Standardprofil des Tenants.</param>
    /// <param name="People">Personen, die einen Key bekommen sollen (höchstens 500).</param>
    public sealed record ApiCreateBatch(string? Tenant, List<ApiCreateBatchPerson>? People, string? Name = null, string? TicketId = null, string? TicketUrl = null,
        string? Note = null, DateOnly? DueDate = null, string? Profile = null);

    /// <summary>Request body of the deprecated ToDo API (until 0.14.2).</summary>
    public sealed record ApiCreateTodo(string? Tenant, string UserPrincipalName, string? TicketId, string? TicketUrl, string? Note, string? Profile, DateOnly? DueDate);

    public sealed record ApiTodo(string Id, string TenantId, string? Tenant, string UserPrincipalName, string? UserDisplayName, string? TicketId, string? TicketUrl, string? Note,
        string? Profile, DateOnly? DueDate, string Status, string Source, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, string? CompletedBy, string? KeySerialNumber,
        string? CancelReason, string BatchId);

    private static async Task<(Dictionary<Guid, string> Tenants, Dictionary<Guid, string> Profiles)> NamesAsync(YlmDbContext db, IEnumerable<RegistrationBatch> batches)
    {
        var tids = batches.Select(b => b.TenantId).Distinct().ToList();
        var tenants = await db.Tenants.Where(t => tids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.DisplayName);
        var profiles = await db.Profiles.ToDictionaryAsync(p => p.Id, p => p.Name);
        return (tenants, profiles);
    }

    private static ApiBatch MapBatch(RegistrationBatch b, Dictionary<Guid, string> tenants, Dictionary<Guid, string> profiles) => new(
        b.Id.ToString(), b.TenantId.ToString(), tenants.GetValueOrDefault(b.TenantId), b.Name, b.Status.ToString(), b.IsRequest, b.Source, b.TicketId, b.TicketUrl, b.Note, b.DueDate,
        profiles.GetValueOrDefault(b.DefaultProfileId), b.CreatedAt, b.CreatedByName, b.CompletedAt,
        b.Items.OrderBy(i => i.Position).Select(i => new ApiBatchPerson(i.Id.ToString(), i.UserPrincipalName, i.UserDisplayName, i.Status.ToString(),
            i.ProfileId is { } p ? profiles.GetValueOrDefault(p) : null, i.ExpectedSerialNumber, i.SerialNumber?.ToString(), i.CompletedAt, i.CompletedByName, i.Note)).ToList());

    /// <summary>Status of a person in the words of the old ToDo API.</summary>
    private static string TodoStatus(RegistrationBatch b, RegistrationBatchItem i) =>
        i.Status == BatchItemStatus.Done ? "Done" : i.Status == BatchItemStatus.Skipped || b.Status != BatchStatus.Open ? "Cancelled" : "Open";

    private static ApiTodo MapTodo(RegistrationBatch b, RegistrationBatchItem i, Dictionary<Guid, string> tenants, Dictionary<Guid, string> profiles) => new(
        i.Id.ToString(), b.TenantId.ToString(), tenants.GetValueOrDefault(b.TenantId), i.UserPrincipalName, i.UserDisplayName, b.TicketId, b.TicketUrl, b.Note,
        profiles.GetValueOrDefault(i.ProfileId ?? b.DefaultProfileId), b.DueDate, TodoStatus(b, i), b.Source ?? "", b.CreatedAt, i.CompletedAt, i.CompletedByName,
        i.SerialNumber?.ToString(), i.Status == BatchItemStatus.Skipped ? i.Note : b.Status == BatchStatus.Cancelled ? L.T("Stapel abgebrochen") : null, b.Id.ToString());

    private static RequestSpec ApiSpec(ClaimsPrincipal p, string? name, string? ticketId, string? ticketUrl, string? note, DateOnly? dueDate, Guid? profileId)
    {
        var actor = ApiScopes.Actor(p);
        var keyName = p.Identity?.Name?.Replace("api:", "") ?? "API";
        return new RequestSpec(name, "API: " + keyName, ticketId, ticketUrl, note, dueDate, profileId, actor.Id);
    }

    private static async Task<Guid> SingleTenantAsync(Func<ClaimsPrincipal, YlmDbContext, string?, Task<List<Guid>>> scope, ClaimsPrincipal p, YlmDbContext db, string? tenant)
    {
        var ids = await scope(p, db, tenant);
        if (ids.Count != 1) throw ApiException.BadRequest("tenant_required", L.T("Bitte den Tenant angeben (ID der Plattform, Entra-Tenant-ID oder Standard-Domain)."));
        return ids[0];
    }

    /// <summary>Public API: batches (read) and request batches from ticket systems (write).</summary>
    public static void MapBatchApi(this RouteGroupBuilder g, Func<ClaimsPrincipal, YlmDbContext, string?, Task<List<Guid>>> scope)
    {
        g.MapGet("/batches", async (ClaimsPrincipal p, YlmDbContext db, string? tenant, string? status, string? ticketId, string? upn, bool? requestsOnly) =>
        {
            var ids = await scope(p, db, tenant);
            var q = db.Batches.AsNoTracking().Include(b => b.Items).Where(b => ids.Contains(b.TenantId));
            if (Enum.TryParse<BatchStatus>(status, true, out var st)) q = q.Where(b => b.Status == st);
            if (!string.IsNullOrWhiteSpace(ticketId)) q = q.Where(b => b.TicketId == ticketId);
            if (!string.IsNullOrWhiteSpace(upn)) q = q.Where(b => b.Items.Any(i => i.UserPrincipalName.ToLower() == upn.ToLower()));
            if (requestsOnly == true) q = q.Where(b => b.IsRequest);
            var items = await q.OrderByDescending(b => b.CreatedAt).Take(200).ToListAsync();
            var (tenants, profiles) = await NamesAsync(db, items);
            return TypedResults.Ok(items.Select(b => MapBatch(b, tenants, profiles)).ToList());
        }).WithSummary("Stapel lesen")
          .WithDescription("Die neuesten 200 Stapel mit ihren Personen. Filter: tenant, status (Open, Completed, Cancelled), ticketId, upn (Stapel, in denen die Person steht), requestsOnly (nur Stapel aus Ticketsystem oder Erinnerung). Status einer Person: Pending, Running, Done, Failed, Skipped.")
          .RequireScope(ApiScopes.BatchesRead);

        g.MapGet("/batches/{id:guid}", async Task<Microsoft.AspNetCore.Http.HttpResults.Results<Microsoft.AspNetCore.Http.HttpResults.Ok<ApiBatch>, Microsoft.AspNetCore.Http.HttpResults.NotFound>> (Guid id, ClaimsPrincipal p, YlmDbContext db) =>
        {
            var ids = await scope(p, db, null);
            var b = await db.Batches.AsNoTracking().Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id && ids.Contains(x.TenantId));
            if (b is null) return TypedResults.NotFound();
            var (tenants, profiles) = await NamesAsync(db, [b]);
            return TypedResults.Ok(MapBatch(b, tenants, profiles));
        }).WithSummary("Einen Stapel abrufen").RequireScope(ApiScopes.BatchesRead);

        g.MapPost("/batches", async (ApiCreateBatch body, ClaimsPrincipal p, YlmDbContext db, IGraphClientFactory graphs, AuditService audit) =>
        {
            var tenantId = await SingleTenantAsync(scope, p, db, body.Tenant);
            var people = new List<RequestPerson>();
            foreach (var person in body.People ?? [])
            {
                if (string.IsNullOrWhiteSpace(person.UserPrincipalName)) throw ApiException.BadRequest("no_user", L.T("userPrincipalName fehlt."));
                people.Add(new RequestPerson(person.UserPrincipalName, await ResolveProfileAsync(db, tenantId, person.Profile), person.SerialNumber));
            }
            var spec = ApiSpec(p, body.Name, body.TicketId, body.TicketUrl, body.Note, body.DueDate, await ResolveProfileAsync(db, tenantId, body.Profile));
            var (batch, _, created) = await AddAsync(db, graphs, audit, ApiScopes.Actor(p), tenantId, spec, people);
            var (tenants, profiles) = await NamesAsync(db, [batch]);
            var dto = MapBatch(batch, tenants, profiles);
            return created ? Results.Created($"/api/v1/batches/{batch.Id}", dto) : Results.Ok(dto);
        }).WithSummary("Stapel für Personen anlegen, die einen Key bekommen sollen")
          .WithDescription("Für Ticketsysteme: legt einen Stapel mit den Personen an, z. B. neue Mitarbeitende aus einem Ticket. Die Keys registriert danach ein Admin in der Oberfläche unter „Stapelregistrierung“ (Key für Key am Agent). Gibt es zur selben ticketId schon einen offenen Stapel, kommen neue Personen dort dazu (200) statt in einen neuen Stapel (201); Personen, die schon drinstehen, werden nicht doppelt eingetragen. Bekommt eine Person ihren Key auf anderem Weg, ist sie im Stapel automatisch erledigt. Personen, die es in Entra ID nicht gibt: 422 mit details.missing.")
          .RequireScope(ApiScopes.BatchesWrite);

        g.MapDelete("/batches/{id:guid}/people/{personId:guid}", async (Guid id, Guid personId, string? reason, ClaimsPrincipal p, YlmDbContext db, AuditService audit) =>
        {
            var ids = await scope(p, db, null);
            var batch = await db.Batches.Include(b => b.Items).FirstOrDefaultAsync(b => b.Id == id && ids.Contains(b.TenantId)) ?? throw ApiException.NotFound(L.T("Stapel"));
            var item = batch.Items.FirstOrDefault(i => i.Id == personId) ?? throw ApiException.NotFound(L.T("Person im Stapel"));
            await WithdrawAsync(db, audit, ApiScopes.Actor(p), batch, item, reason ?? L.T("Im Ticketsystem zurückgezogen"));
            return Results.NoContent();
        }).WithSummary("Person aus einem Stapel zurückziehen")
          .WithDescription("Nur offene oder fehlgeschlagene Personen. Die Person bleibt als übersprungen mit dem Grund (reason) in der Liste.")
          .RequireScope(ApiScopes.BatchesWrite);

        g.MapDelete("/batches/{id:guid}", async (Guid id, string? reason, ClaimsPrincipal p, YlmDbContext db, AuditService audit) =>
        {
            var ids = await scope(p, db, null);
            var batch = await db.Batches.Include(b => b.Items).FirstOrDefaultAsync(b => b.Id == id && ids.Contains(b.TenantId)) ?? throw ApiException.NotFound(L.T("Stapel"));
            if (batch.Status != BatchStatus.Open) throw ApiException.Conflict("closed", L.T("Der Stapel ist bereits abgeschlossen oder abgebrochen."));
            if (batch.Items.Any(i => i.Status == BatchItemStatus.Running))
                throw ApiException.Conflict("batch_running", L.T("Gerade läuft eine Registrierung. Bitte warten, bis sie fertig ist."));
            batch.Status = BatchStatus.Cancelled;
            batch.CompletedAt = DateTimeOffset.UtcNow;
            audit.Add(ApiScopes.Actor(p), AuditActions.BatchCancelled, batch.TenantId, target: batch.Name, details: new
            {
                batch = batch.Id, ticketId = batch.TicketId, ticketUrl = batch.TicketUrl, reason = Clean(reason, 500), counts = BatchService.Counts(batch.Items),
            });
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).WithSummary("Stapel abbrechen")
          .WithDescription("Bricht einen offenen Stapel ab, z. B. wenn das Ticket storniert wurde. Bereits registrierte Keys bleiben registriert. 409, solange gerade eine Registrierung läuft.")
          .RequireScope(ApiScopes.BatchesWrite);
    }

    /// <summary>
    /// The ToDo API until 0.14.2. Kept so that existing ticket system integrations keep working; every ToDo is now a person in a request batch
    /// (the ToDo id is the id of that person). Marked as deprecated in OpenAPI and with a Deprecation header.
    /// </summary>
    public static void MapLegacyTodoApi(this RouteGroupBuilder g, Func<ClaimsPrincipal, YlmDbContext, string?, Task<List<Guid>>> scope)
    {
        const string hint = " Veraltet: bitte /api/v1/batches verwenden. Jedes ToDo ist jetzt eine Person in einem Stapel; die ID des ToDos ist die ID dieser Person, batchId der Stapel.";
        var obsolete = new ObsoleteAttribute("Use /api/v1/batches.");
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers["Deprecation"] = "true";
            ctx.HttpContext.Response.Headers.Append("Link", "</api/v1/batches>; rel=\"successor-version\"");
            return await next(ctx);
        });

        g.MapGet("/todos", async (ClaimsPrincipal p, YlmDbContext db, string? tenant, string? status, string? ticketId, string? upn) =>
        {
            var ids = await scope(p, db, tenant);
            var q = db.Batches.AsNoTracking().Include(b => b.Items).Where(b => ids.Contains(b.TenantId) && b.IsRequest);
            if (!string.IsNullOrWhiteSpace(ticketId)) q = q.Where(b => b.TicketId == ticketId);
            var batches = await q.OrderByDescending(b => b.CreatedAt).Take(1000).ToListAsync();
            var (tenants, profiles) = await NamesAsync(db, batches);
            var list = batches.SelectMany(b => b.Items.Select(i => (b, i)))
                .Where(x => string.IsNullOrWhiteSpace(upn) || x.i.UserPrincipalName.Equals(upn, StringComparison.OrdinalIgnoreCase))
                .Select(x => MapTodo(x.b, x.i, tenants, profiles))
                .Where(t => string.IsNullOrWhiteSpace(status) || t.Status.Equals(status, StringComparison.OrdinalIgnoreCase))
                .Take(1000).ToList();
            return TypedResults.Ok(list);
        }).WithSummary("ToDo-Liste lesen (veraltet)").WithDescription("Personen aus Stapeln von Ticketsystemen und Erinnerungen. Filter: tenant, status (Open, Done, Cancelled), ticketId, upn." + hint)
          .WithMetadata(obsolete).RequireScope(ApiScopes.BatchesRead);

        g.MapGet("/todos/{id:guid}", async Task<Microsoft.AspNetCore.Http.HttpResults.Results<Microsoft.AspNetCore.Http.HttpResults.Ok<ApiTodo>, Microsoft.AspNetCore.Http.HttpResults.NotFound>> (Guid id, ClaimsPrincipal p, YlmDbContext db) =>
        {
            var ids = await scope(p, db, null);
            var b = await db.Batches.AsNoTracking().Include(x => x.Items).FirstOrDefaultAsync(x => ids.Contains(x.TenantId) && x.Items.Any(i => i.Id == id));
            if (b is null) return TypedResults.NotFound();
            var (tenants, profiles) = await NamesAsync(db, [b]);
            return TypedResults.Ok(MapTodo(b, b.Items.First(i => i.Id == id), tenants, profiles));
        }).WithSummary("Ein ToDo abrufen (veraltet)").WithDescription(hint.Trim()).WithMetadata(obsolete).RequireScope(ApiScopes.BatchesRead);

        g.MapPost("/todos", async (ApiCreateTodo body, ClaimsPrincipal p, YlmDbContext db, IGraphClientFactory graphs, AuditService audit) =>
        {
            var tenantId = await SingleTenantAsync(scope, p, db, body.Tenant);
            if (string.IsNullOrWhiteSpace(body.UserPrincipalName)) throw ApiException.BadRequest("no_user", L.T("userPrincipalName fehlt."));
            var profileId = await ResolveProfileAsync(db, tenantId, body.Profile);
            var upn = body.UserPrincipalName.Trim();
            // Wie bisher: steht die Person schon offen in einer Anfrage, kommt diese zurück statt einer zweiten.
            var open = await db.Batches.AsNoTracking().Include(b => b.Items)
                .Where(b => b.TenantId == tenantId && b.IsRequest && b.Status == BatchStatus.Open
                    && b.Items.Any(i => (i.UserPrincipalName.ToLower() == upn.ToLower() || i.EntraUserId == upn) && (i.Status == BatchItemStatus.Pending || i.Status == BatchItemStatus.Failed || i.Status == BatchItemStatus.Running)))
                .OrderBy(b => b.CreatedAt).FirstOrDefaultAsync();
            if (open is not null)
            {
                var (t1, p1) = await NamesAsync(db, [open]);
                return Results.Ok(MapTodo(open, open.Items.First(i => (i.UserPrincipalName.Equals(upn, StringComparison.OrdinalIgnoreCase) || i.EntraUserId == upn)
                    && i.Status is BatchItemStatus.Pending or BatchItemStatus.Failed or BatchItemStatus.Running), t1, p1));
            }
            var spec = ApiSpec(p, null, body.TicketId, body.TicketUrl, body.Note, body.DueDate, null);
            var (batch, items, _) = await AddAsync(db, graphs, audit, ApiScopes.Actor(p), tenantId, spec, [new RequestPerson(upn, profileId, null)]);
            var (tenants, profiles) = await NamesAsync(db, [batch]);
            var item = items[0];
            return Results.Created($"/api/v1/todos/{item.Id}", MapTodo(batch, item, tenants, profiles));
        }).WithSummary("Person auf die ToDo-Liste setzen (veraltet)")
          .WithDescription("Legt einen Stapel mit dieser Person an (bei gleicher ticketId kommt sie in den offenen Stapel des Tickets). Steht die Person schon offen in einem solchen Stapel, kommt dieser Eintrag mit 200 zurück, sonst 201." + hint)
          .WithMetadata(obsolete).RequireScope(ApiScopes.BatchesWrite);

        g.MapDelete("/todos/{id:guid}", async (Guid id, string? reason, ClaimsPrincipal p, YlmDbContext db, AuditService audit) =>
        {
            var ids = await scope(p, db, null);
            var batch = await db.Batches.Include(b => b.Items).FirstOrDefaultAsync(b => ids.Contains(b.TenantId) && b.Items.Any(i => i.Id == id)) ?? throw ApiException.NotFound(L.T("ToDo"));
            await WithdrawAsync(db, audit, ApiScopes.Actor(p), batch, batch.Items.First(i => i.Id == id), reason ?? L.T("Im Ticketsystem zurückgezogen"));
            return Results.NoContent();
        }).WithSummary("Offenes ToDo zurückziehen (veraltet)").WithDescription("Zieht die Person aus ihrem Stapel zurück." + hint)
          .WithMetadata(obsolete).RequireScope(ApiScopes.BatchesWrite);
    }
}
