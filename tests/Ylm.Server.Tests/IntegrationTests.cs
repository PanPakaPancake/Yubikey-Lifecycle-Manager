using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ylm.Agent.Core;
using Ylm.Contracts;
using Ylm.Core;
using Ylm.Server.Data;
using Ylm.Server.Graph;
using Ylm.Server.Integrations;

namespace Ylm.Server.Tests;

/// <summary>V2: Stapel aus dem Ticketsystem über die API (früher ToDo-Liste), Webhooks, Mail-Berichte.</summary>
public sealed class IntegrationTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private FakeGraph _graph = null!;
    private HttpClient _owner = null!;
    private Guid _tenantId;

    public async Task InitializeAsync()
    {
        _graph = new FakeGraph();
        _graph.Users.Add(new GraphUser("u-anna", "anna@contoso.com", "Anna Beispiel", "anna@contoso.com", "Vertrieb", true));
        _graph.Users.Add(new GraphUser("u-ben", "ben@contoso.com", "Ben Muster", "ben@contoso.com", "IT", true));
        _app.Graph.Tenants[_graph.TenantId] = _graph;
        _owner = await _app.LoginAsync("owner@home.example", PlatformRole.Owner);
        await _app.WithDbAsync(async db =>
        {
            var s = await db.Installation.FirstAsync();
            s.OrganizationName = "Muster IT";
            s.ClientId = Guid.NewGuid();
            s.HomeTenantId = Guid.NewGuid();
            var t = new Tenant { EntraTenantId = _graph.TenantId, DisplayName = "Contoso GmbH", DefaultDomain = "contoso.com" };
            db.Tenants.Add(t);
            db.Profiles.Add(new RegistrationProfile { Name = "Standard", IsDefault = true });
            await db.SaveChangesAsync();
            _tenantId = t.Id;
        });
    }

    public async Task DisposeAsync()
    {
        foreach (var a in _agents) await a.DisposeAsync();
        _app.Dispose();
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<HttpClient> ApiClientAsync(bool todoWrite)
    {
        var created = await Json(await _owner.PostAsJsonAsync("/api/api-keys", new { name = todoWrite ? "Ticketsystem" : "Nur lesen", allTenants = true, allowTodoWrite = todoWrite }));
        var c = _app.Client();
        c.DefaultRequestHeaders.Add("X-Api-Key", created.GetProperty("apiKey").GetString());
        return c;
    }

    private async Task RunWebhooksAsync() => await _app.Services.GetRequiredService<IntegrationJobs>().RunWebhooksAsync(CancellationToken.None);

    private async Task<Guid> PairAgentAsync(int serial)
    {
        var device = new SimulatedKeyDevice { SerialNumber = serial };
        var code = (await Json(await _owner.PostAsync("/api/agents/pairing-codes", null))).GetProperty("code").GetString()!;
        var agent = _app.CreateAgent(device);
        _agents.Add(agent);
        Assert.True((await agent.PairAsync("https://ylm.test", code, CancellationToken.None)).Ok);
        for (var i = 0; i < 100 && agent.Status.Connection != BackendConnectionState.Connected; i++) await Task.Delay(100);
        return (await Json(await _owner.GetAsync("/api/agents")))[0].GetProperty("id").GetGuid();
    }

    private readonly List<IAsyncDisposable> _agents = [];

    private async Task RegisterAsync(string entraUserId, Guid agentId)
    {
        var profileId = (await Json(await _owner.GetAsync($"/api/profiles?tenantId={_tenantId}")))[0].GetProperty("id").GetGuid();
        var job = await Json(await _owner.PostAsJsonAsync($"/api/tenants/{_tenantId}/registrations", new { entraUserId, profileId, agentId, performReset = false }));
        for (var i = 0; i < 100 && (await Json(await _owner.GetAsync($"/api/jobs/{job.GetProperty("id")}"))).GetProperty("state").GetString() == "Running"; i++) await Task.Delay(100);
    }

    [Fact]
    public async Task Ticket_system_creates_request_batches_and_registration_completes_them()
    {
        var readOnly = await ApiClientAsync(false);
        var denied = await readOnly.PostAsJsonAsync("/api/v1/batches", new { tenant = "contoso.com", people = new[] { new { userPrincipalName = "anna@contoso.com" } } });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readOnly.GetAsync("/api/v1/batches")).StatusCode);

        var ticket = await ApiClientAsync(true);
        var unknown = await ticket.PostAsJsonAsync("/api/v1/batches", new { tenant = "contoso.com", people = new[] { new { userPrincipalName = "anna@contoso.com" }, new { userPrincipalName = "niemand@contoso.com" } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Contains("niemand@contoso.com", await unknown.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await ticket.PostAsJsonAsync("/api/v1/batches", new { tenant = "contoso.com", ticketUrl = "ftp://x", people = new[] { new { userPrincipalName = "anna@contoso.com" } } })).StatusCode);

        // Ein Ticket mit zwei Personen: ein Stapel. Ohne Tenant reicht bei einem einzigen Tenant der Schlüssel.
        var created = await ticket.PostAsJsonAsync("/api/v1/batches", new
        {
            ticketId = "INC-4711", ticketUrl = "https://tickets.example/INC-4711", note = "Neue Mitarbeitende", dueDate = "2027-01-04", profile = "Standard",
            people = new[] { new { userPrincipalName = "anna@contoso.com" }, new { userPrincipalName = "ben@contoso.com" } },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var batch = await Json(created);
        var batchId = batch.GetProperty("id").GetString();
        Assert.Equal("Ticket INC-4711", batch.GetProperty("name").GetString());
        Assert.True(batch.GetProperty("isRequest").GetBoolean());
        Assert.Equal("Standard", batch.GetProperty("profile").GetString());
        Assert.Equal(2, batch.GetProperty("people").GetArrayLength());

        // Gleiches Ticket erneut: kein zweiter Stapel, Ben nicht doppelt.
        var again = await ticket.PostAsJsonAsync("/api/v1/batches", new { ticketId = "INC-4711", people = new[] { new { userPrincipalName = "ben@contoso.com" } } });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(batchId, (await Json(again)).GetProperty("id").GetString());
        Assert.Equal(2, (await Json(again)).GetProperty("people").GetArrayLength());

        // In der Oberfläche ein Stapel wie jeder andere, mit Ticket.
        var list = await Json(await _owner.GetAsync($"/api/tenants/{_tenantId}/batches"));
        var summary = Assert.Single(list.EnumerateArray());
        Assert.Equal("INC-4711", summary.GetProperty("ticketId").GetString());
        Assert.Equal("Open", summary.GetProperty("status").GetString());

        // Ben bekommt seinen Key im Einzel-Wizard: im Stapel automatisch erledigt.
        await RegisterAsync("u-ben", await PairAgentAsync(50_000_001));
        var loaded = await Json(await ticket.GetAsync($"/api/v1/batches/{batchId}"));
        var ben = loaded.GetProperty("people").EnumerateArray().First(p => p.GetProperty("userPrincipalName").GetString() == "ben@contoso.com");
        Assert.Equal("Done", ben.GetProperty("status").GetString());
        Assert.Equal("50000001", ben.GetProperty("keySerialNumber").GetString());
        Assert.Single((await Json(await ticket.GetAsync("/api/v1/batches?ticketId=INC-4711"))).EnumerateArray());
        Assert.Empty((await Json(await ticket.GetAsync("/api/v1/batches?ticketId=INC-0000"))).EnumerateArray());

        // Anna zieht das Ticketsystem zurück: Stapel ist damit abgeschlossen.
        var anna = loaded.GetProperty("people").EnumerateArray().First(p => p.GetProperty("userPrincipalName").GetString() == "anna@contoso.com").GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.DeleteAsync($"/api/v1/batches/{batchId}/people/{anna}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ticket.DeleteAsync($"/api/v1/batches/{batchId}/people/{anna}?reason=Storniert")).StatusCode);
        var closed = await Json(await ticket.GetAsync($"/api/v1/batches/{batchId}"));
        Assert.Equal("Completed", closed.GetProperty("status").GetString());
        Assert.Equal("Storniert", closed.GetProperty("people").EnumerateArray().First(p => p.GetProperty("id").GetString() == anna).GetProperty("note").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await ticket.DeleteAsync($"/api/v1/batches/{batchId}/people/{anna}")).StatusCode);

        // Ein weiterer Stapel lässt sich ganz abbrechen.
        var other = await Json(await ticket.PostAsJsonAsync("/api/v1/batches", new { people = new[] { new { userPrincipalName = "anna@contoso.com" } } }));
        Assert.Equal("Anfrage: Anna Beispiel", other.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await ticket.DeleteAsync($"/api/v1/batches/{other.GetProperty("id").GetString()}?reason=doppelt")).StatusCode);
        Assert.Equal("Cancelled", (await Json(await ticket.GetAsync($"/api/v1/batches/{other.GetProperty("id").GetString()}"))).GetProperty("status").GetString());

        await _app.WithDbAsync(async db =>
        {
            var actions = await db.AuditEntries.Select(e => e.Action).ToListAsync();
            Assert.Contains("batch.request_created", actions);
            Assert.Contains("batch.request_completed", actions);
            Assert.Contains("batch.request_cancelled", actions);
        });

        // Schreibend nur die bewusst freigegebenen Funktionen (Stapel anlegen, Inventar pflegen, sperren, HTTPS-Zertifikat tauschen); kein Reset, Ausmustern, Löschen.
        var openapi = await (await _app.Client().GetAsync("/openapi/v1.json")).Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(openapi);
        string[] allowedWrites = ["post /api/v1/batches", "delete /api/v1/batches/{id}", "delete /api/v1/batches/{id}/people/{personId}",
            "post /api/v1/todos", "delete /api/v1/todos/{id}", "patch /api/v1/keys/{id}", "post /api/v1/keys/{id}/lock", "put /api/v1/certificate"];
        foreach (var path in doc.RootElement.GetProperty("paths").EnumerateObject())
            foreach (var op in path.Value.EnumerateObject().Where(o => o.Name is "post" or "put" or "patch" or "delete"))
                Assert.Contains($"{op.Name} {path.Name}", allowedWrites);
        // Die frühere ToDo-API ist als veraltet gekennzeichnet.
        Assert.True(doc.RootElement.GetProperty("paths").GetProperty("/api/v1/todos").GetProperty("post").GetProperty("deprecated").GetBoolean());
    }

    [Fact]
    public async Task Deprecated_todo_api_still_works_on_batches()
    {
        var ticket = await ApiClientAsync(true);
        var created = await ticket.PostAsJsonAsync("/api/v1/todos", new { tenant = "contoso.com", userPrincipalName = "ben@contoso.com", ticketId = "INC-4711", ticketUrl = "https://tickets.example/INC-4711", note = "Neuer Mitarbeiter", profile = "Standard" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("true", created.Headers.GetValues("Deprecation").Single());
        var todo = await Json(created);
        Assert.Equal("Open", todo.GetProperty("status").GetString());
        Assert.Equal("Standard", todo.GetProperty("profile").GetString());
        Assert.Equal("INC-4711", todo.GetProperty("ticketId").GetString());
        Assert.StartsWith("API: Ticketsystem", todo.GetProperty("source").GetString());
        var duplicate = await ticket.PostAsJsonAsync("/api/v1/todos", new { tenant = "contoso.com", userPrincipalName = "ben@contoso.com", ticketId = "INC-4712" });
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal(todo.GetProperty("id").GetString(), (await Json(duplicate)).GetProperty("id").GetString());
        var annaTodo = await Json(await ticket.PostAsJsonAsync("/api/v1/todos", new { userPrincipalName = "anna@contoso.com" }));

        // Jedes ToDo ist ein Stapel in der Oberfläche.
        var batches = await Json(await _owner.GetAsync($"/api/tenants/{_tenantId}/batches"));
        Assert.Equal(2, batches.GetArrayLength());
        Assert.All(batches.EnumerateArray(), b => Assert.True(b.GetProperty("isRequest").GetBoolean()));
        Assert.Equal(todo.GetProperty("batchId").GetString(), (await Json(await ticket.GetAsync($"/api/v1/batches/{todo.GetProperty("batchId").GetString()}"))).GetProperty("id").GetString());

        await RegisterAsync("u-ben", await PairAgentAsync(50_000_002));
        var done = await Json(await ticket.GetAsync($"/api/v1/todos/{todo.GetProperty("id").GetString()}"));
        Assert.Equal("Done", done.GetProperty("status").GetString());
        Assert.Equal("50000002", done.GetProperty("keySerialNumber").GetString());
        Assert.Single((await Json(await ticket.GetAsync("/api/v1/todos?ticketId=INC-4711"))).EnumerateArray());
        Assert.Single((await Json(await ticket.GetAsync("/api/v1/todos?status=Open"))).EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await ticket.DeleteAsync($"/api/v1/todos/{annaTodo.GetProperty("id").GetString()}?reason=Storniert")).StatusCode);
        var cancelled = await Json(await ticket.GetAsync($"/api/v1/todos/{annaTodo.GetProperty("id").GetString()}"));
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal("Storniert", cancelled.GetProperty("cancelReason").GetString());
        Assert.Empty((await Json(await ticket.GetAsync("/api/v1/todos?status=Open"))).EnumerateArray());
    }

    [Fact]
    public async Task Old_webhook_event_names_are_mapped()
    {
        var created = await Json(await _owner.PostAsJsonAsync("/api/integrations/webhooks",
            new { name = "Alt", url = "https://hooks.example/ylm", events = new[] { "todo.created", "todo.completed" }, allTenants = true }));
        Assert.Equal(["batch.request_created", "batch.request_completed"], created.GetProperty("webhook").GetProperty("events").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Webhooks_deliver_signed_events_and_retry()
    {
        var created = await Json(await _owner.PostAsJsonAsync("/api/integrations/webhooks",
            new { name = "Ticketsystem", url = "https://hooks.example/ylm", events = new[] { "batch.request_created", "batch.request_cancelled" }, allTenants = true }));
        var secret = created.GetProperty("secret").GetString()!;
        var hookId = created.GetProperty("webhook").GetProperty("id").GetGuid();
        Assert.StartsWith("whsec_", secret);

        // Test-Knopf
        var test = await Json(await _owner.PostAsync($"/api/integrations/webhooks/{hookId}/test", null));
        Assert.True(test.GetProperty("success").GetBoolean());
        Assert.True(_app.Http.Calls.TryDequeue(out var testCall));
        Assert.Equal("webhook.test", testCall.Headers["X-YLM-Event"]);

        var ticket = await ApiClientAsync(true);
        var request = await Json(await ticket.PostAsJsonAsync("/api/v1/batches", new { ticketId = "T-9", people = new[] { new { userPrincipalName = "anna@contoso.com" } } }));
        await Json(await _owner.PostAsJsonAsync($"/api/tenants/{_tenantId}/approvals", new { entraUserIds = new[] { "u-ben" }, custodian = "Tresor", reason = "x" })); // nicht abonniert
        await RunWebhooksAsync();
        Assert.True(_app.Http.Calls.TryDequeue(out var call));
        Assert.Empty(_app.Http.Calls);
        Assert.Equal("batch.request_created", call.Headers["X-YLM-Event"]);
        Assert.Equal(WebhookService.Sign(secret, call.Headers["X-YLM-Timestamp"], call.Body), call.Headers["X-YLM-Signature"]);
        using (var payload = JsonDocument.Parse(call.Body))
        {
            Assert.Equal("anna@contoso.com", payload.RootElement.GetProperty("target").GetString());
            Assert.Equal("Contoso GmbH", payload.RootElement.GetProperty("tenant").GetProperty("name").GetString());
            Assert.Equal("T-9", payload.RootElement.GetProperty("details").GetProperty("ticketId").GetString());
        }

        // Fehler: Wiederholung später, nichts doppelt.
        _app.Http.Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var itemId = request.GetProperty("people")[0].GetProperty("id").GetGuid();
        await Json(await _owner.PostAsync($"/api/batches/{request.GetProperty("id").GetGuid()}/items/{itemId}/skip", null));
        await RunWebhooksAsync();
        await RunWebhooksAsync();
        Assert.Single(_app.Http.Calls);
        var deliveries = await Json(await _owner.GetAsync($"/api/integrations/webhooks/{hookId}/deliveries"));
        var failed = deliveries.EnumerateArray().First(d => d.GetProperty("eventType").GetString() == "batch.request_cancelled");
        Assert.Equal("Pending", failed.GetProperty("status").GetString());
        Assert.Equal(503, failed.GetProperty("lastStatusCode").GetInt32());

        _app.Http.Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.NoContent);
        var retry = await Json(await _owner.PostAsync($"/api/integrations/webhooks/deliveries/{failed.GetProperty("id").GetGuid()}/retry", null));
        Assert.True(retry.GetProperty("success").GetBoolean());

        // Ungültige URL
        Assert.Equal(HttpStatusCode.BadRequest, (await _owner.PostAsJsonAsync("/api/integrations/webhooks", new { name = "x", url = "ftp://x", allTenants = true })).StatusCode);
        var op = await _app.LoginAsync("op@home.example", PlatformRole.Operator);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync("/api/integrations/webhooks")).StatusCode);
    }

    [Fact]
    public async Task Mail_alerts_send_only_selected_events()
    {
        // Ohne Empfänger geht es nicht.
        Assert.Equal(HttpStatusCode.BadRequest, (await _owner.PostAsJsonAsync("/api/integrations/webhooks",
            new { name = "x", channel = "Mail", recipients = Array.Empty<string>(), allTenants = true })).StatusCode);
        var created = await Json(await _owner.PostAsJsonAsync("/api/integrations/webhooks",
            new { name = "Sicherheit", channel = "Mail", recipients = new[] { "it@contoso.com; chef@contoso.com" }, events = new[] { "approval.requested" }, allTenants = true }));
        Assert.Equal(JsonValueKind.Null, created.GetProperty("secret").ValueKind);
        var alertId = created.GetProperty("webhook").GetProperty("id").GetGuid();
        Assert.Equal("Mail", created.GetProperty("webhook").GetProperty("channel").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _owner.PostAsync($"/api/integrations/webhooks/{alertId}/secret", null)).StatusCode);

        // Ohne Mailserver: Zustellung schlägt mit verständlicher Meldung fehl und wird wiederholt.
        await Json(await _owner.PostAsJsonAsync($"/api/tenants/{_tenantId}/approvals", new { entraUserIds = new[] { "u-ben" }, custodian = "Tresor", reason = "Notfallkonto" }));
        await RunWebhooksAsync();
        Assert.Empty(_app.Mail.Sent);
        var pending = (await Json(await _owner.GetAsync($"/api/integrations/webhooks/{alertId}/deliveries")))[0];
        Assert.Equal("Pending", pending.GetProperty("status").GetString());
        Assert.Contains("Mailserver", pending.GetProperty("lastError").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await _owner.PutAsJsonAsync("/api/integrations/smtp",
            new { host = "smtp.contoso.com", port = 587, security = "StartTls", fromAddress = "ylm@contoso.com" })).StatusCode);
        var retry = await Json(await _owner.PostAsync($"/api/integrations/webhooks/deliveries/{pending.GetProperty("id").GetGuid()}/retry", null));
        Assert.True(retry.GetProperty("success").GetBoolean());
        Assert.True(_app.Mail.Sent.TryDequeue(out var alert));
        Assert.Equal(["it@contoso.com", "chef@contoso.com"], alert.Mail.To);
        Assert.Contains("Freigabe beantragt", alert.Mail.Subject);
        Assert.Contains("Contoso GmbH", alert.Mail.Subject);
        Assert.Contains("Notfallkonto", alert.Mail.Text);

        // Nicht ausgewähltes Ereignis: keine Mail. Der Webhook-Weg bekommt nichts.
        var ticket = await ApiClientAsync(true);
        await Json(await ticket.PostAsJsonAsync("/api/v1/batches", new { people = new[] { new { userPrincipalName = "anna@contoso.com" } } }));
        await RunWebhooksAsync();
        Assert.Empty(_app.Mail.Sent);
        Assert.Empty(_app.Http.Calls);

        // Test-Knopf schickt eine Testmail.
        var test = await Json(await _owner.PostAsync($"/api/integrations/webhooks/{alertId}/test", null));
        Assert.True(test.GetProperty("success").GetBoolean());
        Assert.True(_app.Mail.Sent.TryDequeue(out var testMail));
        Assert.Contains("Testereignis", testMail.Mail.Subject);
    }

    [Fact]
    public async Task Mail_reports_are_scheduled_and_sent_with_pdf()
    {
        var schedule = new { name = "Wochenbericht", recipients = new[] { "it@contoso.com; chef@contoso.com" }, allTenants = true, frequency = "Weekly", dayOfWeek = 1, dayOfMonth = 1, hour = 7, timeZone = "Europe/Berlin", includeCsv = true };
        var notConfigured = await Json(await _owner.PostAsJsonAsync("/api/integrations/reports", schedule));
        var id = notConfigured.GetProperty("id").GetGuid();
        Assert.Equal(2, notConfigured.GetProperty("recipients").GetArrayLength());
        Assert.Equal(HttpStatusCode.Conflict, (await _owner.PostAsync($"/api/integrations/reports/{id}/send", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _owner.PutAsJsonAsync("/api/integrations/smtp",
            new { host = "smtp.contoso.com", port = 587, security = "StartTls", username = "ylm", password = "geheim", fromAddress = "ylm@contoso.com", fromName = "YubiKeys" })).StatusCode);
        var smtp = await Json(await _owner.GetAsync("/api/integrations/smtp"));
        Assert.True(smtp.GetProperty("hasPassword").GetBoolean());
        Assert.False(smtp.TryGetProperty("password", out _));

        Assert.Equal(HttpStatusCode.NoContent, (await _owner.PostAsJsonAsync("/api/integrations/smtp/test", new { to = "it@contoso.com" })).StatusCode);
        Assert.True(_app.Mail.Sent.TryDequeue(out var testMail));
        Assert.Equal("geheim", testMail.Password);

        await Json(await _owner.PostAsync($"/api/integrations/reports/{id}/send", null));
        Assert.True(_app.Mail.Sent.TryDequeue(out var report));
        Assert.Equal(["it@contoso.com", "chef@contoso.com"], report.Mail.To);
        Assert.Contains(report.Mail.Attachments, a => a.ContentType == "application/pdf" && a.Content.Length > 1000);
        Assert.Contains(report.Mail.Attachments, a => a.ContentType == "text/csv");
        Assert.Contains("Wochenbericht", report.Mail.Subject);

        // Fällige Berichte gehen im Hintergrund raus; Fehler werden am Bericht angezeigt.
        await _app.WithDbAsync(async db =>
        {
            var s = await db.ReportSchedules.FindAsync(id);
            s!.NextRunAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        });
        _app.Mail.Fail = new InvalidOperationException("Relay denied");
        await _app.Services.GetRequiredService<IntegrationJobs>().RunScheduledAsync(CancellationToken.None);
        var after = (await Json(await _owner.GetAsync("/api/integrations/reports")))[0];
        Assert.False(after.GetProperty("lastSucceeded").GetBoolean());
        Assert.Contains("Relay denied", after.GetProperty("lastError").GetString());
        Assert.True(after.GetProperty("nextRunAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
    }

    [Fact]
    public void Next_run_respects_time_zone_and_frequency()
    {
        var weekly = new ReportSchedule { Frequency = ReportFrequency.Weekly, DayOfWeek = 1, Hour = 7, TimeZone = "Europe/Berlin" };
        // Donnerstag, 19.11.2026 12:00 UTC → Montag, 23.11.2026 07:00 Berlin = 06:00 UTC
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 6, 0, 0, TimeSpan.Zero), ReportMailService_NextRun(weekly, new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero)));
        var daily = new ReportSchedule { Frequency = ReportFrequency.Daily, Hour = 7, TimeZone = "Europe/Berlin" };
        // Sommerzeit: 07:00 Berlin = 05:00 UTC
        Assert.Equal(new DateTimeOffset(2026, 7, 2, 5, 0, 0, TimeSpan.Zero), ReportMailService_NextRun(daily, new DateTimeOffset(2026, 7, 1, 6, 0, 0, TimeSpan.Zero)));
        var monthly = new ReportSchedule { Frequency = ReportFrequency.Monthly, DayOfMonth = 1, Hour = 8, TimeZone = "UTC" };
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), ReportMailService_NextRun(monthly, new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero)));
    }

    private static DateTimeOffset ReportMailService_NextRun(ReportSchedule s, DateTimeOffset after) => ReportMailService.NextRun(s, after);

}
