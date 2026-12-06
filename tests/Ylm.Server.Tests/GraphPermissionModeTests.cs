using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ylm.Core;
using Ylm.Server.Data;
using Ylm.Server.Infrastructure;
using Ylm.Server.Setup;

namespace Ylm.Server.Tests;

public class GraphPermissionModeTests
{
    [Fact]
    public void Full_mode_requires_full_method_permission()
    {
        var o = new YlmOptions();
        Assert.False(o.PasskeyPermissionsOnly);
        Assert.Contains(SetupService.FullMethodPermission, SetupService.RequiredPermissionsFor(o));
        Assert.DoesNotContain(SetupService.PasskeyPermission, SetupService.RequiredPermissionsFor(o));
    }

    [Fact]
    public void Passkey_mode_swaps_the_method_permission()
    {
        var o = new YlmOptions { GraphPermissionMode = " Passkeys " };
        var required = SetupService.RequiredPermissionsFor(o);
        Assert.True(o.PasskeyPermissionsOnly);
        Assert.DoesNotContain(SetupService.FullMethodPermission, required);
        Assert.Contains(SetupService.PasskeyPermission, required);
        Assert.Contains(SetupService.MethodReadPermission, required);
        Assert.Contains("Policy.Read.All", required);
        Assert.Equal(SetupService.RequiredApplicationPermissions.Length + 1, required.Length);
    }

    [Fact]
    public void Full_permission_still_satisfies_passkey_mode()
    {
        var o = new YlmOptions { GraphPermissionMode = "passkeys" };
        Assert.Empty(SetupService.MissingPermissions(o, SetupService.RequiredApplicationPermissions));
        var withoutRead = SetupService.RequiredPermissionsFor(o).Where(p => p != SetupService.MethodReadPermission);
        Assert.Equal([SetupService.MethodReadPermission], SetupService.MissingPermissions(o, withoutRead));
    }

    [Fact]
    public void Passkey_permissions_do_not_satisfy_full_mode()
    {
        var o = new YlmOptions();
        var granted = SetupService.RequiredPermissionsFor(new YlmOptions { GraphPermissionMode = "passkeys" });
        Assert.Equal([SetupService.FullMethodPermission], SetupService.MissingPermissions(o, granted));
    }

    [Fact]
    public async Task Passkey_mode_blocks_tap_and_method_removal()
    {
        using var app = new TestApp();
        app.Settings["Ylm:GraphPermissionMode"] = "passkeys";
        var graph = new FakeGraph();
        app.Graph.Tenants[graph.TenantId] = graph;
        graph.Users.Add(new Ylm.Server.Graph.GraphUser("u-sms", "bernd@contoso.com", "Bernd SMS", null, null, true));
        graph.OtherMethods["u-sms"] = [new Ylm.Server.Graph.GraphAuthMethod("p2", "phone", "mobilePhone", null, "+49 170 7654321", null)];
        var owner = await app.LoginAsync("owner@home.example", PlatformRole.Owner);
        var tenant = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            var t = new Tenant { EntraTenantId = graph.TenantId, DisplayName = "Contoso", Status = TenantStatus.Active };
            db.Tenants.Add(t);
            await db.SaveChangesAsync();
            tenant = t.Id;
        });

        var me = JsonDocument.Parse(await owner.GetStringAsync("/api/me")).RootElement;
        Assert.True(me.GetProperty("passkeyPermissionsOnly").GetBoolean());
        var permissions = me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.DoesNotContain("IssueTemporaryAccessPass", permissions);
        Assert.DoesNotContain("RemoveAuthMethods", permissions);
        Assert.Contains("ReadReports", permissions);

        var url = $"/api/tenants/{tenant}/rollout";
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(url + "/taps", new { userIds = new[] { "u-sms" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync(url + "/users/u-sms/methods/phone/p2")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(url + "/remove-methods", new { userIds = new[] { "u-sms" }, kinds = new[] { "phone" } })).StatusCode);
        Assert.Single(graph.OtherMethods["u-sms"]);
    }
}
