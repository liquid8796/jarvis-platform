using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Jarvis.McpServer.Infrastructure;
using Jarvis.McpServer.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Validation;

namespace Jarvis.Server.Tests;

public sealed partial class OAuthFlowTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Grant_preserves_the_device_access_chosen_at_consent_on_refresh(bool allDevices)
    {
        using var app = new ServerFixture();
        using var admin = await app.Admin();
        using var client = app.Client();
        var flow = await ConsentAsync(admin, client);
        var singleId = flow.Form["deviceId"];
        if (allDevices) flow.Form["deviceId"] = "@all";
        var code = await ApproveAsync(admin, flow);
        using var exchange = await client.PostAsync("/connect/token", new FormUrlEncodedContent(ExchangeForm(flow, code)));
        exchange.EnsureSuccessStatusCode();
        var token = await exchange.Content.ReadFromJsonAsync<JsonElement>();
        using var scope = app.Services.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<OpenIddictValidationService>();
        async Task<CurrentAccess.McpGrant> CheckGrant(JsonElement tokens)
        {
            var principal = await validator.ValidateAccessTokenAsync(tokens.GetProperty("access_token").GetString()!);
            Assert.Equal(allDevices ? "all_enabled" : null, principal.FindFirstValue("jarvis_devices_access"));
            Assert.Equal(allDevices ? null : singleId, principal.FindFirstValue("jarvis_device"));
            return await CurrentAccess.RequireMcpGrantAsync(new DefaultHttpContext { User = principal },
                scope.ServiceProvider.GetRequiredService<AppDbContext>(), CancellationToken.None);
        }
        Assert.Equal(singleId, Assert.Single((await CheckGrant(token)).Devices).Id);
        // The wider opt-in includes a newly enrolled PC. Narrow grants keep their original device.
        await ServerFixture.Csrf(admin);
        using var second = await admin.PostAsJsonAsync("/api/devices", new { name = "Second PC" });
        second.EnsureSuccessStatusCode();
        using var refreshed = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = flow.ClientId, ["refresh_token"] = token.GetProperty("refresh_token").GetString()!,
            ["deviceId"] = allDevices ? singleId : "@all"
        }));
        refreshed.EnsureSuccessStatusCode();
        var refreshedGrant = await CheckGrant(await refreshed.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal(allDevices, refreshedGrant.AllDevices);
        Assert.Equal(allDevices ? 2 : 1, refreshedGrant.Devices.Count);
        Assert.Contains(refreshedGrant.Devices, d => d.Id == singleId);
    }

    [Fact]
    public async Task Account_grant_refresh_stops_when_its_owner_is_disabled()
    {
        using var app = new ServerFixture();
        using var admin = await app.Admin();
        using var client = app.Client();
        var flow = await ConsentAsync(admin, client);
        flow.Form["deviceId"] = "@all";
        using var exchange = await client.PostAsync("/connect/token",
            new FormUrlEncodedContent(ExchangeForm(flow, await ApproveAsync(admin, flow))));
        exchange.EnsureSuccessStatusCode();
        var token = await exchange.Content.ReadFromJsonAsync<JsonElement>();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Users.SingleAsync(u => u.Email == ServerFixture.AdminEmail)).Status = "disabled";
            await db.SaveChangesAsync();
        }
        using var refreshed = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = flow.ClientId, ["refresh_token"] = token.GetProperty("refresh_token").GetString()!
        }));
        Assert.False(refreshed.IsSuccessStatusCode);
        Assert.DoesNotContain("\"access_token\"", await refreshed.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Consent_rejects_a_second_device_field_instead_of_broadening_access()
    {
        using var app = new ServerFixture();
        using var admin = await app.Admin();
        using var client = app.Client();
        var flow = await ConsentAsync(admin, client);
        var fields = new[] { KeyValuePair.Create("deviceId", "@all") }.Concat(flow.Form);
        using var response = await admin.PostAsync(flow.Action, new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }
}
