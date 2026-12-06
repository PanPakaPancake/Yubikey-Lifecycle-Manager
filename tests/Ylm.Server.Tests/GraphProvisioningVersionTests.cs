using System.Net;
using System.Text;
using Ylm.Server.Graph;

namespace Ylm.Server.Tests;

/// <summary>Registrierung im Auftrag nutzt Graph v1.0 und weicht nur bei unbekanntem Pfad auf beta aus.</summary>
public sealed class GraphProvisioningVersionTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add($"{request.Method} {Uri.UnescapeDataString(request.RequestUri!.AbsolutePath)}");
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private const string Options = """{"publicKey":{"challenge":"abc","rp":{"id":"login.microsoft.com"}},"challengeTimeoutDateTime":"2026-12-05T12:05:00Z"}""";
    private const string Method = """{"id":"m1","displayName":"YubiKey","aaGuid":"ee882879-721c-4913-9775-3dfcce97072a","createdDateTime":"2026-12-05T12:00:00Z"}""";
    private static readonly NewFido2Credential Credential = new("cred", "client", "att");

    private static GraphClient Client(StubHandler handler) => new(new HttpClient(handler), _ => Task.FromResult("x.e30.x"), "https://graph.test");

    [Fact]
    public async Task Uses_v1_for_creation_options_and_registration()
    {
        var handler = new StubHandler(req => req.Method == HttpMethod.Get ? Json(HttpStatusCode.OK, Options) : Json(HttpStatusCode.Created, Method));
        var graph = Client(handler);

        var options = await graph.GetCreationOptionsAsync("u1");
        var method = await graph.RegisterFido2MethodAsync("u1", "YubiKey", Credential);

        Assert.Equal("abc", options.PublicKey.GetProperty("challenge").GetString());
        Assert.Equal("m1", method.Id);
        Assert.Equal(["GET /v1.0/users/u1/authentication/fido2Methods/creationOptions", "POST /v1.0/users/u1/authentication/fido2Methods"], handler.Requests);
    }

    [Fact]
    public async Task Falls_back_to_beta_when_v1_does_not_know_the_path()
    {
        var handler = new StubHandler(req =>
        {
            var path = Uri.UnescapeDataString(req.RequestUri!.AbsolutePath);
            if (path.StartsWith("/v1.0/") && req.Method == HttpMethod.Get)
                return Json(HttpStatusCode.BadRequest, """{"error":{"code":"BadRequest","message":"Resource not found for the segment 'creationOptions'."}}""");
            if (path.StartsWith("/v1.0/"))
                return Json(HttpStatusCode.NotFound, """{"error":{"code":"BadRequest","message":"Resource not found for the segment 'fido2Methods'."}}""");
            return req.Method == HttpMethod.Get ? Json(HttpStatusCode.OK, Options) : Json(HttpStatusCode.Created, Method);
        });
        var graph = Client(handler);

        await graph.GetCreationOptionsAsync("u1", 7);
        await graph.RegisterFido2MethodAsync("u1", "YubiKey", Credential);

        Assert.Contains("GET /beta/users/u1/authentication/fido2Methods/creationOptions(challengeTimeoutInMinutes=7)", handler.Requests);
        Assert.Contains("POST /beta/users/u1/authentication/fido2Methods", handler.Requests);
    }

    [Fact]
    public async Task Rejected_passkey_is_not_sent_twice()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.BadRequest, """{"error":{"code":"BadRequest","message":"Attestation is not valid."}}"""));
        var graph = Client(handler);

        var e = await Assert.ThrowsAsync<GraphException>(() => graph.RegisterFido2MethodAsync("u1", "YubiKey", Credential));

        Assert.Equal(400, e.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Missing_permission_does_not_fall_back()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.Forbidden, """{"error":{"code":"Authorization_RequestDenied","message":"Insufficient privileges."}}"""));
        var graph = Client(handler);

        await Assert.ThrowsAsync<GraphException>(() => graph.GetCreationOptionsAsync("u1"));

        Assert.Single(handler.Requests);
    }
}
