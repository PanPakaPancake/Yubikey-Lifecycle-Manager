using System.Globalization;
using Microsoft.Extensions.Options;
using Ylm.Server.Infrastructure;
using Ylm.Contracts.Localization;

namespace Ylm.Server.Security;

/// <summary>
/// Erneute Bestätigung (Step-up) vor kritischen Aktionen: Benutzer und Rollen, API-Schlüssel, Anmeldeverfahren,
/// Benachrichtigungsziele, Hosting, App-Zertifikat, Tenant-Offboarding. Liegt die Anmeldung länger als
/// <see cref="YlmOptions.RecentSignInMinutes"/> zurück, antwortet der Server mit 403 <c>reauth_required</c>;
/// die Oberfläche fragt dann Passkey, Microsoft-Anmeldung bzw. Passwort und TOTP ab und wiederholt die Aktion.
/// Eine gestohlene Sitzung (Cookie) reicht damit nicht für diese Aktionen.
/// </summary>
public static class RecentSignIn
{
    public const string ErrorCode = "reauth_required";

    public static TBuilder RequireRecentSignIn<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var options = http.RequestServices.GetRequiredService<IOptions<YlmOptions>>().Value;
            if (!options.DemoMode && options.RecentSignInMinutes > 0 && !IsRecent(http.User, options.RecentSignInMinutes,
                    (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow()))
            {
                return Results.Json(new ApiError(ErrorCode,
                    L.T("Bitte bestätigen Sie diese Aktion mit einer erneuten Anmeldung.")), statusCode: 403);
            }
            return await next(ctx);
        });

    public static bool IsRecent(System.Security.Claims.ClaimsPrincipal user, int minutes, DateTimeOffset now)
    {
        var value = user.FindFirst(YlmClaims.AuthTime)?.Value;
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) return false;
        var at = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return at <= now.AddMinutes(1) && now - at <= TimeSpan.FromMinutes(minutes);
    }
}
