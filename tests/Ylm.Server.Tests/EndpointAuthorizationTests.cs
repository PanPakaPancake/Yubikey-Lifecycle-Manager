using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Ylm.Server.Tests;

/// <summary>
/// Sicher per Standard: Jeder Endpunkt verlangt eine Anmeldung, außer er steht in der Liste unten.
/// Neue öffentliche Endpunkte müssen hier bewusst ergänzt werden (Review!).
/// </summary>
public sealed class EndpointAuthorizationTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    /// <summary>Endpunkte ohne Anmeldung. Präfix-Einträge enden auf *.</summary>
    private static readonly string[] Anonymous =
    [
        "GET /healthz",
        "GET /internal/restart-check",          // eigener Bearer: UPDATER_TOKEN
        "GET /metrics",                         // eigener Bearer: YLM_METRICS_TOKEN, ohne Token 404
        "GET /openapi/{documentName}.json",
        "GET /api/docs*",
        "GET /api/me",                          // antwortet selbst mit 401 und setupComplete
        "GET /api/public/branding*",            // Logo und Farben für Anmeldeseite und Passkey-Infoseiten
        "POST /api/agent/pair",                 // Kopplungscode, Ratenbegrenzung
        "GET /api/key-confirmations/{token}",   // Bestandsbestätigung per Link, Token im Fragment, Ratenbegrenzung
        "POST /api/key-confirmations/{token}",
        "* /api/setup/*",                       // nur vor Abschluss der Einrichtung, mit Setup-Token
        "GET /auth/*",
        "POST /auth/*",
        " /api/{**rest}",                       // JSON-404
        "GET,HEAD {*path:nonfile}",             // Web-Oberfläche
    ];

    private static bool Allowed(string entry)
    {
        foreach (var a in Anonymous)
        {
            var (aMethod, aPath) = (a[..a.IndexOf(' ')], a[(a.IndexOf(' ') + 1)..]);
            var (eMethod, ePath) = (entry[..entry.IndexOf(' ')], entry[(entry.IndexOf(' ') + 1)..]);
            var methodOk = aMethod == "*" || aMethod == eMethod;
            var pathOk = aPath.EndsWith('*') ? ePath.StartsWith(aPath[..^1], StringComparison.Ordinal) : ePath == aPath;
            if (methodOk && pathOk) return true;
        }
        return false;
    }

    [Fact]
    public void Only_listed_endpoints_are_anonymous_and_none_lacks_a_rule()
    {
        _ = _app.Client();
        var endpoints = _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.NotEmpty(endpoints);
        var unexpected = new List<string>();
        foreach (var e in endpoints)
        {
            var methods = string.Join(",", e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []);
            var entry = $"{methods} {e.RoutePattern.RawText}";
            if (e.Metadata.GetMetadata<IAllowAnonymous>() is not null && !Allowed(entry)) unexpected.Add(entry);
        }
        Assert.True(unexpected.Count == 0, "Unerwartet öffentliche Endpunkte: " + string.Join("; ", unexpected));
    }

    [Theory]
    [InlineData("/api/platform/login")]
    [InlineData("/api/tenants")]
    [InlineData("/api/agents")]
    [InlineData("/api/audit")]
    public async Task Api_without_sign_in_is_401(string path)
    {
        var c = _app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Web_ui_and_unknown_api_paths_load_without_sign_in()
    {
        var c = _app.Client();
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/gibt-es-nicht")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/healthz")).StatusCode);
    }
}
