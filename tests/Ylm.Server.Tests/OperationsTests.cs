using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Ylm.Server.Operations;
using Ylm.Server.Updates;

namespace Ylm.Server.Tests;

public sealed class OperationsTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Healthz_reports_version_and_database()
    {
        var res = await _app.Client().GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ok", body.GetProperty("status").GetString());
        Assert.Equal("ok", body.GetProperty("database").GetString());
        Assert.Equal(UpdateService.CurrentVersion, body.GetProperty("version").GetString());
    }

    [Fact]
    public async Task Metrics_are_off_without_token()
    {
        var res = await _app.Client().GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Metrics_need_the_token()
    {
        using var app = _app.WithWebHostBuilder(b => b.UseSetting("Ylm:MetricsToken", "geheim-123"));
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://ylm.test") });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/metrics")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "falsch");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/metrics")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "geheim-123");
        var res = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.StartsWith("text/plain", res.Content.Headers.ContentType?.ToString());
        var text = await res.Content.ReadAsStringAsync();
        Assert.Contains($"ylm_info{{version=\"{UpdateService.CurrentVersion}\"}} 1", text);
        Assert.Contains("ylm_up_database 1", text);
        Assert.Contains("ylm_agents_connected 0", text);
        Assert.Contains("ylm_tenants 0", text);
        Assert.Contains("ylm_webhook_deliveries{status=\"pending\"} 0", text);
    }

    [Theory]
    [InlineData("Bearer abc", "abc", true)]
    [InlineData("Bearer  abc ", "abc", true)]
    [InlineData("bearer abc", "abc", false)]
    [InlineData("Bearer abcd", "abc", false)]
    [InlineData("", "abc", false)]
    public void Token_comparison(string header, string token, bool ok) =>
        Assert.Equal(ok, OperationsEndpoints.TokenMatches(header, token));
}
