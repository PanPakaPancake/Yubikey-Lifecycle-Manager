using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ylm.Core;
using Ylm.Server.Data;

namespace Ylm.Server.Tests;

/// <summary>Zusatzfelder mit „Als Tag zeigen“: Chips in der Inventarliste, Filter und Abschalten pro Tenant.</summary>
public sealed class FieldTagTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private HttpClient _owner = null!;
    private Guid _tenantA, _tenantB, _fieldId;

    public async Task InitializeAsync()
    {
        _owner = await _app.LoginAsync("owner@home.example", PlatformRole.Owner);
        await _app.WithDbAsync(async db =>
        {
            var a = new Tenant { EntraTenantId = Guid.NewGuid(), DisplayName = "Kunde A", Status = TenantStatus.Active };
            var b = new Tenant { EntraTenantId = Guid.NewGuid(), DisplayName = "Kunde B", Status = TenantStatus.Active };
            db.Tenants.AddRange(a, b);
            var herkunft = new CustomFieldDefinition { Key = "herkunft", Label = "Herkunft", Type = CustomFieldType.Select, Options = ["LOG-IN", "Shop"] };
            db.CustomFields.Add(herkunft);
            db.CustomFields.Add(new CustomFieldDefinition { Key = "inventar", Label = "Inventarnummer", Type = CustomFieldType.Text, ShowAsTag = false, SortOrder = 1 });
            await db.SaveChangesAsync();
            _tenantA = a.Id; _tenantB = b.Id; _fieldId = herkunft.Id;
            YubiKey Key(Guid tenant, int serial, string? origin) => new()
            {
                TenantId = tenant, SerialNumber = serial, Status = KeyStatus.InStock, Source = KeySource.Platform, Tags = ["Charge 1"],
                CustomFields = origin is null ? new() { ["inventar"] = "4711" } : new() { ["herkunft"] = origin, ["inventar"] = "4711" },
            };
            db.Keys.AddRange(Key(a.Id, 3001, "LOG-IN"), Key(a.Id, 3002, "Shop"), Key(a.Id, 3003, null), Key(b.Id, 3004, "LOG-IN"));
            await db.SaveChangesAsync();
        });
    }

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private static int[] Serials(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(k => k.GetProperty("serialNumber").GetInt32()).Order().ToArray();

    [Fact]
    public async Task Inventory_list_shows_tag_fields_and_filters_by_value()
    {
        var page = await Json(await _owner.GetAsync($"/api/keys?tenantId={_tenantA}&sort=serial"));
        var first = page.GetProperty("items")[0];
        var chips = first.GetProperty("fieldTags").EnumerateArray().ToList();
        // Inventarnummer ist nicht als Tag markiert und erscheint deshalb nicht.
        Assert.Single(chips);
        Assert.Equal("Herkunft", chips[0].GetProperty("label").GetString());
        Assert.Equal("LOG-IN", chips[0].GetProperty("value").GetString());

        Assert.Equal(new[] { 3001, 3004 }, Serials(await Json(await _owner.GetAsync("/api/keys?field=herkunft%3Dlog-in"))));
        Assert.Equal(new[] { 3002 }, Serials(await Json(await _owner.GetAsync($"/api/keys?tenantId={_tenantA}&field=herkunft%3DShop"))));
        Assert.Equal(HttpStatusCode.BadRequest, (await _owner.GetAsync("/api/keys?field=kaputt")).StatusCode);

        var options = await Json(await _owner.GetAsync($"/api/field-tags?tenantId={_tenantA}"));
        var o = Assert.Single(options.EnumerateArray());
        Assert.Equal("herkunft", o.GetProperty("key").GetString());
        Assert.Equal(["LOG-IN", "Shop"], o.GetProperty("values").EnumerateArray().Select(v => v.GetString()));
    }

    [Fact]
    public async Task Tenant_can_switch_the_chip_off_for_an_inherited_field()
    {
        var res = await _owner.PutAsJsonAsync($"/api/tenants/{_tenantB}/fields", new
        {
            local = Array.Empty<object>(),
            overrides = new[] { new { fieldId = _fieldId, disabled = false, label = "Herkunft", required = false, options = new[] { "LOG-IN", "Shop" }, showAsTag = false } },
        });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());

        var b = await Json(await _owner.GetAsync($"/api/keys?tenantId={_tenantB}"));
        Assert.Empty(b.GetProperty("items")[0].GetProperty("fieldTags").EnumerateArray());
        var config = await Json(await _owner.GetAsync($"/api/tenants/{_tenantB}/fields/config"));
        var herkunft = config.EnumerateArray().First(f => f.GetProperty("key").GetString() == "herkunft");
        Assert.False(herkunft.GetProperty("showAsTag").GetBoolean());
        Assert.Equal("Modified", herkunft.GetProperty("state").GetString());
        // Tenant A bleibt unverändert.
        var a = await Json(await _owner.GetAsync($"/api/keys?tenantId={_tenantA}&sort=serial"));
        Assert.Single(a.GetProperty("items")[0].GetProperty("fieldTags").EnumerateArray());
    }

    [Fact]
    public async Task People_view_carries_tags_and_field_tags()
    {
        await _app.WithDbAsync(async db =>
        {
            var k = db.Keys.First(x => x.SerialNumber == 3001);
            k.Status = KeyStatus.Active;
            db.Set<KeyRegistration>().Add(new KeyRegistration { KeyId = k.Id, TenantId = _tenantA, EntraUserId = "u1", UserPrincipalName = "anna@a.example", UserDisplayName = "Anna", EntraMethodId = "m1" });
            await db.SaveChangesAsync();
        });
        var o = await Json(await _owner.GetAsync($"/api/assignments?tenantId={_tenantA}"));
        var key = Assert.Single(o.GetProperty("keys").EnumerateArray());
        Assert.Equal(["Charge 1"], key.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("LOG-IN", key.GetProperty("fieldTags")[0].GetProperty("value").GetString());
    }
}
