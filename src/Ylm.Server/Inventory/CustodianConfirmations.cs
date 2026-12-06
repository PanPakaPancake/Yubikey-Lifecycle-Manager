using System.Net;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ylm.Contracts.Localization;
using Ylm.Core;
using Ylm.Server.Audit;
using Ylm.Server.Data;
using Ylm.Server.Infrastructure;
using Ylm.Server.Integrations;
using Ylm.Server.Security;

namespace Ylm.Server.Inventory;

/// <summary>
/// Bestandsbestätigung: Verwahrer geteilter und Breakglass-Keys bestätigen per Link ohne Anmeldung, dass der Key noch da ist.
/// Der Link enthält ein zufälliges Token; gespeichert wird nur dessen Hash. Ein neuer Link macht ältere offene Links ungültig.
/// </summary>
public static class CustodianConfirmations
{
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromDays(14);
    public const int MaxCommentLength = 500;

    public sealed record CreateRequest(string? SendTo);
    public sealed record ManualRequest(string? Note);
    public sealed record AnswerRequest(bool Present, string? Comment);

    public static void MapCustodianConfirmations(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/keys/{id:guid}").RequireAuthorization();

        g.MapGet("/confirmations", async (Guid id, CurrentUser cu, YlmDbContext db) =>
        {
            var key = await db.Keys.AsNoTracking().FirstOrDefaultAsync(k => k.Id == id) ?? throw ApiException.NotFound(L.T("Key"));
            await cu.RequireKeyAccessAsync(key.TenantId, Permission.ReadInventory);
            var list = await db.KeyConfirmations.AsNoTracking().Where(c => c.KeyId == id).OrderByDescending(c => c.CreatedAt).Take(20)
                .Select(c => new { c.Id, c.CreatedAt, c.ExpiresAt, c.CreatedByName, c.AnsweredAt, c.Present, c.Comment }).ToListAsync();
            return Results.Ok(list);
        });

        g.MapPost("/confirmations", async (Guid id, CreateRequest body, HttpContext http, CurrentUser cu, YlmDbContext db, AuditService audit,
            ReportMailService mail, IOptions<YlmOptions> options, CancellationToken ct) =>
        {
            var key = await db.Keys.Include(k => k.Tenant).FirstOrDefaultAsync(k => k.Id == id, ct) ?? throw ApiException.NotFound(L.T("Key"));
            var user = await cu.RequireKeyAccessAsync(key.TenantId, Permission.ManageInventory);
            if (key.TenantId is null || key.Status != KeyStatus.Active)
                throw ApiException.BadRequest("invalid", L.T("Eine Bestandsbestätigung gibt es nur für ausgegebene Keys eines Tenants."));
            string? sendTo = null;
            if (!string.IsNullOrWhiteSpace(body.SendTo))
            {
                if (!MailAddress.TryCreate(body.SendTo.Trim(), out var address))
                    throw ApiException.BadRequest("invalid_email", L.T("Bitte eine gültige E-Mail-Adresse angeben."));
                sendTo = address.Address;
            }

            var now = DateTimeOffset.UtcNow;
            // Ältere offene Links verfallen, damit immer nur ein Link je Key gilt.
            foreach (var old in await db.KeyConfirmations.Where(c => c.KeyId == id && c.AnsweredAt == null && c.ExpiresAt > now).ToListAsync(ct))
                old.ExpiresAt = now;
            var token = TokenHashing.NewSecret();
            var confirmation = new KeyConfirmation
            {
                KeyId = key.Id, TenantId = key.TenantId.Value, TokenHash = TokenHashing.Hash(token), CreatedAt = now, ExpiresAt = now + LinkLifetime,
                CreatedByName = user.DisplayName,
            };
            db.KeyConfirmations.Add(confirmation);
            var baseUrl = options.Value.PublicBaseUrl ?? (await db.Installation.AsNoTracking().FirstOrDefaultAsync(ct))?.PublicBaseUrl ?? $"{http.Request.Scheme}://{http.Request.Host}";
            var url = $"{baseUrl.TrimEnd('/')}/bestand#{token}";
            audit.Add(AuditService.User(user), AuditActions.KeyConfirmationRequested, key.TenantId, key.Id, key.SerialNumber?.ToString(),
                new { custodian = key.Custodian, sentTo = sendTo, confirmation.ExpiresAt });
            await db.SaveChangesAsync(ct);

            if (sendTo is not null)
            {
                var subject = L.F($"Bitte bestätigen: YubiKey {key.SerialNumber} ist noch bei Ihnen");
                var text = L.F($"Sie verwahren den YubiKey {key.SerialNumber} ({key.Model}) für {key.Tenant?.DisplayName}. Bitte bestätigen Sie über den folgenden Link, ob der Key noch vorhanden ist. Der Link gilt bis {confirmation.ExpiresAt.ToLocalTime():dd.MM.yyyy}.");
                await mail.SendMailAsync(new OutgoingMail([sendTo], subject,
                    $"<p>{WebUtility.HtmlEncode(text)}</p><p><a href=\"{WebUtility.HtmlEncode(url)}\">{WebUtility.HtmlEncode(L.T("Bestand bestätigen"))}</a></p>",
                    text + "\n\n" + url, []), ct);
            }
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { url, confirmation.ExpiresAt, mailed = sendTo is not null });
        });

        // Ein Admin hat den Key selbst gesehen (z. B. beim Rundgang).
        g.MapPost("/custody-confirmed", async (Guid id, ManualRequest body, CurrentUser cu, YlmDbContext db, AuditService audit) =>
        {
            var key = await db.Keys.Include(k => k.Registrations).FirstOrDefaultAsync(k => k.Id == id) ?? throw ApiException.NotFound(L.T("Key"));
            var user = await cu.RequireKeyAccessAsync(key.TenantId, Permission.ManageInventory);
            if (key.TenantId is null || key.Status != KeyStatus.Active)
                throw ApiException.BadRequest("invalid", L.T("Eine Bestandsbestätigung gibt es nur für ausgegebene Keys eines Tenants."));
            key.CustodianConfirmedAt = DateTimeOffset.UtcNow;
            audit.Add(AuditService.User(user), AuditActions.KeyCustodianConfirmed, key.TenantId, key.Id, key.SerialNumber?.ToString(),
                new { custodian = key.Custodian, via = "admin", note = Trim(body.Note) });
            await db.SaveChangesAsync();
            return Results.Ok(KeyEndpoints.ToDto(key, true));
        });

        // Ohne Anmeldung: der Verwahrer öffnet den Link. Gleiche Drosselung wie bei der Anmeldung.
        var pub = app.MapGroup("/api/key-confirmations").AllowAnonymous().RequireRateLimiting(SecurityHeaders.AuthRateLimit);

        pub.MapGet("/{token}", async (string token, HttpContext http, YlmDbContext db, CancellationToken ct) =>
        {
            var (c, key) = await FindAsync(db, token, ct);
            http.Response.Headers.CacheControl = "no-store";
            var org = (await db.Installation.AsNoTracking().FirstOrDefaultAsync(ct))?.OrganizationName;
            return Results.Ok(new
            {
                Organization = org, TenantName = key.Tenant?.DisplayName, key.SerialNumber, key.Model, key.FormFactor,
                Usage = key.Usage.ToString(), key.Custodian, c.ExpiresAt, c.AnsweredAt, c.Present,
            });
        });

        pub.MapPost("/{token}", async (string token, AnswerRequest body, HttpContext http, YlmDbContext db, AuditService audit, CancellationToken ct) =>
        {
            var (c, key) = await FindAsync(db, token, ct);
            if (c.AnsweredAt is not null) throw ApiException.Conflict("answered", L.T("Diese Bestätigung wurde schon abgegeben."));
            var now = DateTimeOffset.UtcNow;
            c.AnsweredAt = now;
            c.Present = body.Present;
            c.Comment = Trim(body.Comment);
            var actor = new AuditActor(ActorType.User, null, L.F($"Verwahrer per Link ({key.Custodian ?? L.T("unbekannt")})"));
            if (body.Present)
            {
                key.CustodianConfirmedAt = now;
                audit.Add(actor, AuditActions.KeyCustodianConfirmed, key.TenantId, key.Id, key.SerialNumber?.ToString(), new { custodian = key.Custodian, via = "link", comment = c.Comment });
            }
            else
            {
                // Kein automatisches Sperren: ein Admin prüft und sperrt über „Verloren oder defekt …“.
                audit.Add(actor, AuditActions.KeyReportedMissing, key.TenantId, key.Id, key.SerialNumber?.ToString(), new { custodian = key.Custodian, comment = c.Comment });
            }
            await db.SaveChangesAsync(ct);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { c.AnsweredAt, c.Present });
        });
    }

    private static async Task<(KeyConfirmation Confirmation, YubiKey Key)> FindAsync(YlmDbContext db, string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100) throw ApiException.NotFound(L.T("Link"));
        var hash = TokenHashing.Hash(token);
        var c = await db.KeyConfirmations.FirstOrDefaultAsync(x => x.TokenHash == hash, ct);
        // Abgelaufene Links verhalten sich wie unbekannte; beantwortete bleiben lesbar, damit die Seite das Ergebnis zeigen kann.
        if (c is null || (c.AnsweredAt is null && c.ExpiresAt <= DateTimeOffset.UtcNow)) throw ApiException.NotFound(L.T("Link"));
        var key = await db.Keys.Include(k => k.Tenant).FirstOrDefaultAsync(k => k.Id == c.KeyId, ct) ?? throw ApiException.NotFound(L.T("Link"));
        return (c, key);
    }

    private static string? Trim(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length > MaxCommentLength ? s[..MaxCommentLength] : s;
    }
}
