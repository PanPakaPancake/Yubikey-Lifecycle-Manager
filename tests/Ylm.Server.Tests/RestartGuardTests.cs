using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ylm.Core;
using Ylm.Server.Registration;

namespace Ylm.Server.Tests;

/// <summary>
/// Ein Update oder die Sicherheitsupdates starten den Server neu. Solange Registrierungen laufen oder PIN-Briefe
/// nur im Arbeitsspeicher liegen, lehnt der Server das ab, außer der Admin bestätigt es bewusst (force).
/// </summary>
public sealed class RestartGuardTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _factory = null!;
    private readonly List<string> _updaterCalls = [];

    private sealed class Updater(List<string> calls) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (calls) calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return Task.FromResult(request.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.Accepted) { Content = JsonContent.Create(new { state = "running" }) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { state = "idle" }) });
        }
    }

    public Task InitializeAsync()
    {
        _factory = _app.WithWebHostBuilder(b =>
        {
            b.UseSetting("Ylm:UpdaterUrl", "http://updater:8090");
            b.UseSetting("Ylm:UpdaterToken", "updater-secret");
            b.UseSetting("Ylm:UpdateCheckEnabled", "false");
            b.ConfigureServices(s => s.AddHttpClient("updates").ConfigurePrimaryHttpMessageHandler(() => new Updater(_updaterCalls)));
        });
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        _app.Dispose();
        return Task.CompletedTask;
    }

    private async Task<HttpClient> OwnerAsync()
    {
        var c = _factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://ylm.test") });
        c.DefaultRequestHeaders.Add("X-YLM-CSRF", "1");
        (await c.PostAsJsonAsync("/auth/dev-login", new { upn = "owner@home.example", role = PlatformRole.Owner.ToString() })).EnsureSuccessStatusCode();
        return c;
    }

    private async Task<JsonElement> RestartCheckAsync(string token)
    {
        var c = _factory.CreateClient(new() { BaseAddress = new Uri("http://ylm.test") });
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await c.GetAsync("/internal/restart-check");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    [Fact]
    public async Task Pending_pin_letter_blocks_update_until_downloaded_or_forced()
    {
        var owner = await OwnerAsync();
        var me = JsonDocument.Parse(await owner.GetStringAsync("/api/me")).RootElement;
        var userId = Guid.Parse(me.GetProperty("user").GetProperty("id").GetString()!);
        var letters = _factory.Services.GetRequiredService<PinLetterStore>();
        var letterId = letters.Add(userId, [1, 2, 3], "PIN-Brief.pdf");

        var info = JsonDocument.Parse(await owner.GetStringAsync("/api/platform/updates")).RootElement;
        Assert.True(info.GetProperty("activity").GetProperty("busy").GetBoolean());
        Assert.Equal(1, info.GetProperty("activity").GetProperty("pendingLetters").GetInt32());
        Assert.True((await RestartCheckAsync("updater-secret")).GetProperty("busy").GetBoolean());

        var blocked = await owner.PostAsJsonAsync("/api/platform/updates/apply", new { version = "9.9.9" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("restart_busy", await blocked.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync("/api/platform/updates/refresh", null)).StatusCode);
        Assert.DoesNotContain(_updaterCalls, c => c.StartsWith("POST"));

        Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsync("/api/platform/updates/refresh?force=true", null)).StatusCode);
        Assert.Contains("POST /refresh", _updaterCalls);

        // Nach dem Herunterladen darf der Neustart den Brief verlieren.
        (await owner.GetAsync($"/api/pin-letters/{letterId}")).EnsureSuccessStatusCode();
        Assert.False((await RestartCheckAsync("updater-secret")).GetProperty("busy").GetBoolean());
        Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsJsonAsync("/api/platform/updates/apply", new { version = "9.9.9" })).StatusCode);
    }

    [Fact]
    public async Task Running_job_counts_as_busy()
    {
        var jobs = _factory.Services.GetRequiredService<JobStore>();
        var job = jobs.Add(new OperationJob { UserId = Guid.NewGuid(), TenantId = null, Kind = "registration" });

        var check = await RestartCheckAsync("updater-secret");
        Assert.True(check.GetProperty("busy").GetBoolean());
        Assert.Equal(1, check.GetProperty("runningJobs").GetInt32());

        job.State = JobState.Succeeded;
        Assert.False((await RestartCheckAsync("updater-secret")).GetProperty("busy").GetBoolean());
    }

    [Fact]
    public async Task Restart_check_needs_the_updater_token()
    {
        var c = _factory.CreateClient(new() { BaseAddress = new Uri("http://ylm.test") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/internal/restart-check")).StatusCode);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "falsch");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/internal/restart-check")).StatusCode);
    }
}
