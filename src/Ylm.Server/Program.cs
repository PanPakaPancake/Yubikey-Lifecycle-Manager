using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Scalar.AspNetCore;
using Ylm.Contracts;
using Ylm.Server.Agents;
using Ylm.Server.Audit;
using Ylm.Server.Data;
using Ylm.Server.Demo;
using Ylm.Server.Graph;
using Ylm.Server.Infrastructure;
using Ylm.Server.Inventory;
using Ylm.Server.Profiles;
using Ylm.Server.PublicApi;
using Ylm.Server.Registration;
using Ylm.Server.Reporting;
using Ylm.Server.Secrets;
using Ylm.Server.Security;
using Ylm.Server.Operations;
using Ylm.Server.Setup;
using Ylm.Server.Tenants;
using Ylm.Server.Users;
using Ylm.Contracts.Localization;

// Container health check without curl: `dotnet Ylm.Server.dll --healthcheck`.
if (args.Contains("--healthcheck"))
{
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        var res = await http.GetAsync("http://localhost:8080/healthz");
        return res.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception) { return 1; }
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<YlmOptions>(builder.Configuration.GetSection(YlmOptions.Section));
var ylm = builder.Configuration.GetSection(YlmOptions.Section).Get<YlmOptions>() ?? new YlmOptions();
var dataDir = Path.GetFullPath(ylm.DataDirectory, builder.Environment.ContentRootPath);
Directory.CreateDirectory(dataDir);

builder.Services.AddDbContext<YlmDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Postgres") ?? "Host=localhost;Database=ylm;Username=ylm;Password=ylm"));

var keyRingDir = Path.Combine(dataDir, "keys");
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("YubikeyLifecycleManager")
    .PersistKeysToFileSystem(new DirectoryInfo(keyRingDir));
// Schlüsselschutz: mit YLM_DATA_PROTECTION_KEY (in .env, außerhalb des Datenordners) werden die Schlüssel verschlüsselt abgelegt.
byte[]? keyRingKey = string.IsNullOrWhiteSpace(ylm.DataProtectionKey) ? null : Ylm.Server.Security.KeyRingProtection.DeriveKey(ylm.DataProtectionKey);
if (keyRingKey is not null)
{
    dataProtection.AddKeyManagementOptions(o => o.XmlEncryptor = new Ylm.Server.Security.KeyRingEncryptor(keyRingKey));
    // Schlüssel aus der Zeit vor dem Schutz einmalig verschlüsseln, bevor Data Protection sie liest.
    var migrated = Ylm.Server.Security.KeyRingProtection.EncryptExistingKeys(keyRingDir, keyRingKey);
    if (migrated > 0) Console.WriteLine($"Schlüsselschutz: {migrated} vorhandene Data-Protection-Schlüssel verschlüsselt.");
}
builder.Services.AddSingleton(new Ylm.Server.Security.KeyRingInfo(keyRingDir, keyRingKey));

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddHttpContextAccessor();
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddHttpClient("graph", c => c.Timeout = TimeSpan.FromSeconds(60));

builder.Services.AddSingleton<ISecretStore>(sp => new FileSecretStore(Path.Combine(dataDir, "secrets"), sp.GetRequiredService<IDataProtectionProvider>()));
builder.Services.AddSingleton<AppCertificateService>();
builder.Services.AddSingleton<IGraphClientFactory, GraphClientFactory>();
builder.Services.AddSingleton<AgentRegistry>();
builder.Services.AddSingleton<AgentGateway>();
builder.Services.AddSingleton<JobStore>();
builder.Services.AddSingleton<PinLetterStore>();
builder.Services.AddSingleton<RestartGuard>();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<PlatformSignIn>();
builder.Services.AddScoped<LocalAuthService>();
builder.Services.AddScoped<RecoveryCodeService>();
builder.Services.AddSingleton<Ylm.Server.Updates.UpdateService>();
builder.Services.AddScoped<Ylm.Server.Updates.HostingService>();
builder.Services.AddHttpClient("updates", c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddMemoryCache();
builder.Services.AddScoped<SetupService>();
builder.Services.AddSingleton<IEntraBootstrap, EntraBootstrap>();
builder.Services.AddSingleton<SetupSignInStore>();
builder.Services.AddScoped<TenantCheckService>();
builder.Services.AddScoped<SyncService>();
builder.Services.AddScoped<Ylm.Server.Secrets.CertificateRenewalService>();
builder.Services.AddScoped<KeyService>();
builder.Services.AddScoped<RegistrationService>();
builder.Services.AddScoped<BatchService>();
builder.Services.AddScoped<SharedKeyService>();
builder.Services.AddScoped<Ylm.Server.Integrations.WebhookService>();
builder.Services.AddScoped<Ylm.Server.Integrations.ReportMailService>();
builder.Services.AddSingleton<Ylm.Server.Integrations.IMailSender, Ylm.Server.Integrations.SmtpMailSender>();
builder.Services.AddHttpClient(Ylm.Server.Integrations.WebhookService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(Ylm.Server.Integrations.WebhookTargets.CreateHandler);
builder.Services.AddSingleton<Ylm.Server.Integrations.IntegrationJobs>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Ylm.Server.Integrations.IntegrationJobs>());
builder.Services.AddScoped<DashboardService>();
builder.Services.AddScoped<ExportService>();
builder.Services.AddScoped<AssignmentService>();
builder.Services.AddScoped<AdvisoryService>();
builder.Services.AddScoped<ReminderService>();
builder.Services.AddScoped<Ylm.Server.Rollout.RolloutService>();
builder.Services.AddSingleton<Ylm.Server.Protection.ProtectedAccountService>();
builder.Services.AddScoped<Ylm.Server.Setup.BrandingService>();
builder.Services.AddHostedService<BackgroundJobs>();
// Demo-Modus (docker-compose.demo.yml): erfundene Tenants statt Microsoft Graph, keine Mails, Anmeldung per Rollenwahl.
if (ylm.DemoMode)
{
    builder.Services.AddDemoServices();
    builder.Services.AddScoped<DemoSeeder>();
}

builder.Services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, EntraOidcOptionsSetup>();
builder.Services.AddAuthentication(AuthSchemes.Cookie)
    .AddCookie(AuthSchemes.Cookie, o =>
    {
        o.Cookie.Name = "ylm.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(10);
        o.SlidingExpiration = true;
        o.Events.OnRedirectToLogin = ctx =>
        {
            // API und Agent-Hub bekommen 401 statt der Login-Seite: Der Agent erkennt daran ein abgelaufenes Token
            // („Bitte neu koppeln“). Mit der Weiterleitung sah er nur „Invalid negotiation response“.
            if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/hubs")) ctx.Response.StatusCode = 401;
            else ctx.Response.Redirect("/login?returnUrl=" + Uri.EscapeDataString(ctx.Request.Path + ctx.Request.QueryString));
            return Task.CompletedTask;
        };
        o.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = 403;
            return Task.CompletedTask;
        };
    })
    .AddOpenIdConnect(AuthSchemes.Entra, _ => { })
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(AuthSchemes.ApiKey, _ => { })
    .AddScheme<AuthenticationSchemeOptions, AgentTokenAuthenticationHandler>(AuthSchemes.Agent, _ => { });

var signedInPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder(AuthSchemes.Cookie)
    .RequireAuthenticatedUser().RequireClaim(YlmClaims.UserId).Build();
builder.Services.AddAuthorizationBuilder()
    .SetDefaultPolicy(signedInPolicy)
    // Sicher per Standard: Jeder Endpunkt ohne eigene Regel verlangt eine Anmeldung. Öffentliche Endpunkte
    // markieren das ausdrücklich mit AllowAnonymous (Liste in EndpointAuthorizationTests).
    .SetFallbackPolicy(signedInPolicy)
    .AddPolicy("ApiKey", p => p.AddAuthenticationSchemes(AuthSchemes.ApiKey).RequireAuthenticatedUser().RequireClaim(YlmClaims.ApiKeyId));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy(AgentEndpoints.PairingRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    // Anmeldung und Kontoeinrichtung ohne Anmeldung: bremst Durchprobieren und das Füllen des Speichers mit WebAuthn-Anfragen.
    o.AddPolicy(SecurityHeaders.AuthRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddSignalR(o =>
{
    o.MaximumParallelInvocationsPerClient = 2;
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
    o.KeepAliveInterval = TimeSpan.FromSeconds(15);
}).AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddOpenApi(PublicApiEndpoints.GroupName, o =>
{
    o.ShouldInclude = d => d.GroupName == PublicApiEndpoints.GroupName;
    o.AddDocumentTransformer((doc, _, _) =>
    {
        doc.Info = new OpenApiInfo
        {
            Title = "Yubikey Lifecycle Manager – API",
            Version = "v1",
            Description = L.F($"Zugriff auf das YubiKey-Inventar für externe Tools. Authentifizierung mit API-Schlüssel im Header X-Api-Key. Jeder Schlüssel gilt für alle oder ausgewählte Tenants und hat eigene Rechte; bei jedem Endpunkt steht, welches Recht er braucht. Ohne das Recht antwortet die API mit 403. Rechte: {(string.Join("; ", ApiScopes.Catalog.Select(c => $"{c.Id} ({c.Label}{(c.Write ? ", schreibend" : "")})")))}. GET /api/v1/me zeigt Tenants und Rechte des verwendeten Schlüssels."),
        };
        doc.Components ??= new OpenApiComponents();
        doc.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        doc.Components.SecuritySchemes["ApiKey"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = ApiKeyAuthenticationHandler.HeaderName,
            Description = L.T("API-Schlüssel aus „Globale Einstellungen → API-Schlüssel“. Format ylm_<präfix>_<geheimnis>."),
        };
        doc.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("ApiKey", doc)] = [] }];
        return Task.CompletedTask;
    });
    // Benötigtes Recht je Endpunkt in die Beschreibung schreiben.
    o.AddOperationTransformer((op, ctx, _) =>
    {
        var scope = ctx.Description.ActionDescriptor.EndpointMetadata.OfType<RequiresApiScope>().FirstOrDefault()?.Scope;
        var info = ApiScopes.Catalog.FirstOrDefault(c => c.Id == scope);
        var note = info is null ? L.T("Braucht kein besonderes Recht.") : L.F($"Benötigtes Recht: `{info.Id}` ({info.Label}).");
        op.Description = string.IsNullOrWhiteSpace(op.Description) ? note : op.Description + "\n\n" + note;
        // Veraltete Endpunkte (z. B. die frühere ToDo-Liste) als deprecated kennzeichnen.
        if (ctx.Description.ActionDescriptor.EndpointMetadata.OfType<ObsoleteAttribute>().Any()) op.Deprecated = true;
        return Task.CompletedTask;
    });
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    // Ohne Einschränkung könnte jeder, der Port 8080 direkt erreicht, Absender-IP (Rate-Limit), Schema und Host vortäuschen.
    if (!ylm.TrustedProxies.Any(p => p?.Trim() == "*"))
        foreach (var network in ProxyTrust.Networks(ylm.TrustedProxies)) o.KnownIPNetworks.Add(network);
});

var app = builder.Build();
if (keyRingKey is null && !app.Environment.IsEnvironment("Testing"))
    app.Logger.LogWarning("Schlüsselschutz aus: YLM_DATA_PROTECTION_KEY ist nicht gesetzt, die Data-Protection-Schlüssel liegen unverschlüsselt im Datenordner. Installationsskript erneut ausführen (docs/BETRIEB.md).");

app.UseForwardedHeaders();
app.UseMiddleware<SecurityHeaders>();
app.UseMiddleware<RequestLanguageMiddleware>();
app.UseMiddleware<ApiExceptionMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<CsrfHeaderMiddleware>();

app.MapOperations();
app.MapAuth(app.Environment, ylm);
app.MapLocalAuth();
if (ylm.DemoMode) app.MapDemo();
Ylm.Server.Updates.UpdateEndpoints.MapUpdates(app);
Ylm.Server.Updates.HostingEndpoints.MapHosting(app);
app.MapSetup();
app.MapUsers();
app.MapRoles();
app.MapTenants();
app.MapKeys();
Ylm.Server.Security.KeyRingInfo.Map(app);
Ylm.Server.Inventory.CustodianConfirmations.MapCustodianConfirmations(app);
app.MapKeyUsage();
app.MapKeyBulk();
app.MapProfiles();
app.MapCustomFields();
app.MapGroupProfiles();
app.MapAgents();
app.MapRegistration();
app.MapBatches();
app.MapSharedKeys();
app.MapApprovals();
Ylm.Server.Integrations.IntegrationEndpoints.MapIntegrations(app);
app.MapReporting();
app.MapReminders();
Ylm.Server.Rollout.RolloutEndpoints.MapRollout(app);
Ylm.Server.Rollout.RolloutMetrics.MapRolloutHistory(app);
Ylm.Server.Setup.BrandingEndpoints.MapBranding(app);
Ylm.Server.Secrets.CertificateEndpoints.MapAppCertificate(app);
app.MapAudit();
app.MapPublicApi();
app.MapApiKeyManagement();
app.MapHub<AgentHub>(AgentProtocol.HubPath);
app.MapOpenApi("/openapi/{documentName}.json").AllowAnonymous();
app.MapScalarApiReference("/api/docs", o => o.WithTitle("YLM API").WithOpenApiRoutePattern("/openapi/{documentName}.json")).AllowAnonymous();
app.MapFallback("/api/{**rest}", () => Results.Json(new ApiError("not_found", L.T("Unbekannter Endpunkt.")), statusCode: 404)).AllowAnonymous();
// Die Web-Oberfläche (Single-Page-App) lädt ohne Anmeldung; sie leitet selbst zur Anmeldeseite.
app.MapFallbackToFile("index.html").AllowAnonymous();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<YlmDbContext>();
    await db.Database.MigrateAsync();
    await DemoMode.GuardAsync(db, dataDir, ylm.DemoMode);
    if (!await db.Profiles.AnyAsync())
    {
        db.Profiles.Add(ProfileEndpoints.CreateStandard());
        await db.SaveChangesAsync();
    }
    if (ylm.DemoMode) await scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedAsync(dataDir);
    await scope.ServiceProvider.GetRequiredService<SetupService>().EnsureSetupTokenAsync();
}

await app.RunAsync();
return 0;

public partial class Program;
