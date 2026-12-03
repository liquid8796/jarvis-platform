using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Agent.Core;
using Jarvis.Agent.Core.Plugins;
using Jarvis.McpServer.Domain;
using Jarvis.McpServer.Infrastructure;
using Jarvis.Protocol;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jarvis.Server.Tests;

public sealed class MultiDeviceMcpIntegrationTests
{
    private const string ProbeName = "test__multi_device_route";
    private const string Callback = "https://client.example/callback";
    private const string Resource = "https://jarvis.test/mcp";

    [Fact]
    public async Task Account_session_open_selects_only_requested_pc_and_keeps_its_handle_bound()
    {
        using var app = new ServerFixture();
        using var owner = await app.Admin();
        await using var liquid = await TaskAgentPeer.ConnectAsync(app, owner, new RouteProbe("Liquid"));
        await using var chubb = await TaskAgentPeer.ConnectAsync(app, owner, new RouteProbe("Chubb"));
        await UpdateDeviceAsync(owner, liquid.DeviceId, "Liquid");
        await UpdateDeviceAsync(owner, chubb.DeviceId, "Chubb");
        using var account = await GrantAsync(app, owner, "@all");

        var selectLiquid = new { device = "liquid", label = "Liquid only" };
        var session = await OpenAsync(account, selectLiquid);
        Assert.Equal(liquid.DeviceId, session.DeviceId);
        var schema = SchemaGuard.Compile(await SessionOpenSchemaAsync(account));
        Assert.True(SchemaGuard.Matches(schema, WireJson.Element(selectLiquid)));
        AssertRoute(await ProbeAsync(account, session.Handle, "selected"), liquid, session, "Liquid", "selected", liquid.Workspace);

        var dualSelector = new { device = liquid.DeviceId, _jarvis = new { device = "LIQUID", sessionHandle = session.Handle } };
        Assert.True(SchemaGuard.Matches(schema, WireJson.Element(dualSelector)));
        Assert.Equal(session.Id, (await OpenAsync(account, dualSelector)).Id);
        Assert.Equal(session.Id, (await OpenAsync(account, new { _jarvis = new { sessionHandle = session.Handle } })).Id);

        Rejected(await CallAsync(account, "session__open", new { }));
        Rejected(await CallAsync(account, "session__open", new { device = "unknown" }));
        Rejected(await CallAsync(account, "session__open", new { device = "Liquid", _jarvis = new { device = chubb.DeviceId } }));
        Rejected(await CallAsync(account, "session__open", new { device = chubb.DeviceId, _jarvis = new { sessionHandle = session.Handle } }));
        await EnrollAsync(owner, "Liquid");
        Rejected(await CallAsync(account, "session__open", new { device = "Liquid" }));
        Assert.Equal(session.Id, Assert.Single(liquid.Connection.GetLocalSessionOverview()).Identity.SessionId);
        Assert.Empty(chubb.Connection.GetLocalSessionOverview());
    }

    [Fact]
    public async Task Single_device_session_open_accepts_its_own_selector_and_keeps_other_pcs_out_of_scope()
    {
        using var app = new ServerFixture();
        using var owner = await app.Admin();
        await using var liquid = await TaskAgentPeer.ConnectAsync(app, owner);
        await using var chubb = await TaskAgentPeer.ConnectAsync(app, owner);
        await UpdateDeviceAsync(owner, liquid.DeviceId, "Liquid");
        await UpdateDeviceAsync(owner, chubb.DeviceId, "Chubb");
        using var single = await GrantAsync(app, owner, liquid.DeviceId);

        var schema = SchemaGuard.Compile(await SessionOpenSchemaAsync(single));
        foreach (var selection in new object[] { new { }, new { device = "Liquid" }, new { _jarvis = new { device = liquid.DeviceId } } })
        {
            var session = await OpenAsync(single, selection);
            Assert.True(SchemaGuard.Matches(schema, WireJson.Element(selection)));
            Assert.Equal(liquid.DeviceId, session.DeviceId);
        }
        Rejected(await CallAsync(single, "session__open", new { device = chubb.DeviceId }));
        Rejected(await CallAsync(single, "session__open", new { device = liquid.DeviceId, _jarvis = new { device = "Chubb" } }));
        Assert.Equal(3, liquid.Connection.GetLocalSessionOverview().Count);
        Assert.Empty(chubb.Connection.GetLocalSessionOverview());
    }

    [Fact]
    public async Task Account_grant_routes_overlapping_calls_to_both_agents_and_keeps_each_chat_workspace()
    {
        using var app = new ServerFixture();
        using var owner = await app.Admin();
        var overlap = new OverlappingCalls();
        var firstProbe = new RouteProbe("first-agent", overlap);
        var secondProbe = new RouteProbe("second-agent", overlap);
        await using var first = await TaskAgentPeer.ConnectAsync(app, owner, firstProbe);
        var firstDisconnects = 0;
        first.Connection.ConnectionChanged += online => { if (!online) Interlocked.Increment(ref firstDisconnects); };
        await using var second = await TaskAgentPeer.ConnectAsync(app, owner, secondProbe);
        await UpdateDeviceAsync(owner, first.DeviceId, "Workstation Alpha");
        await UpdateDeviceAsync(owner, second.DeviceId, "Laptop Beta");

        using var firstChat = await GrantAsync(app, owner, "@all");
        using var secondChat = await AnotherChatAsync(app, firstChat.DefaultRequestHeaders.Authorization!);
        using var extraFirstChat = await AnotherChatAsync(app, firstChat.DefaultRequestHeaders.Authorization!);
        var devices = Body(await CallAsync(firstChat, "jarvis__list_devices", new { })).GetProperty("devices").EnumerateArray().ToArray();
        Assert.Equal(new[] { first.DeviceId, second.DeviceId }.Order(), devices.Select(d => d.GetProperty("id").GetString()!).Order());
        Assert.All(devices, device => Assert.True(device.GetProperty("online").GetBoolean()));
        Assert.Contains(devices, device => device.GetProperty("name").GetString() == "Workstation Alpha");
        Assert.Contains(devices, device => device.GetProperty("name").GetString() == "Laptop Beta");

        // Name selection is case-insensitive, while the opaque handle binds subsequent calls to an exact device.
        var a = await OpenAsync(firstChat, "workstation alpha", "First device, first chat");
        var b = await OpenAsync(secondChat, second.DeviceId, "Second device chat");
        var a2 = await OpenAsync(extraFirstChat, first.DeviceId, "First device, separate chat");
        Assert.Equal(first.DeviceId, a.DeviceId);
        Assert.Equal(second.DeviceId, b.DeviceId);
        Assert.Equal(first.DeviceId, a2.DeviceId);
        Assert.Equal(3, new[] { a.Id, b.Id, a2.Id }.Distinct().Count());
        Assert.Equal(3, new[] { a.Handle, b.Handle, a2.Handle }.Distinct().Count());

        // Each probe waits until both real WebSocket requests have entered their respective Agents.
        var routed = await Task.WhenAll(
            ProbeAsync(firstChat, a.Handle, "overlap:first"),
            ProbeAsync(secondChat, b.Handle, "overlap:second")).WaitAsync(TimeSpan.FromSeconds(20));
        AssertRoute(routed[0], first, a, "first-agent", "overlap:first", first.Workspace);
        AssertRoute(routed[1], second, b, "second-agent", "overlap:second", second.Workspace);
        Assert.Equal(2, overlap.Entered);
        Assert.Equal(routed[0].GetProperty("ownerId").GetString(), routed[1].GetProperty("ownerId").GetString());

        var selected = Path.Combine(first.Workspace, "first-chat-only");
        Directory.CreateDirectory(selected);
        Succeeded(await CallAsync(firstChat, "workspace__set", new
        {
            _jarvis = new { sessionHandle = a.Handle }, path = selected, expectedRevision = 0
        }));
        AssertRoute(await ProbeAsync(firstChat, a.Handle, "selected"), first, a, "first-agent", "selected", selected);
        AssertRoute(await ProbeAsync(extraFirstChat, a2.Handle, "separate-chat"), first, a2, "first-agent", "separate-chat", first.Workspace);
        AssertRoute(await ProbeAsync(secondChat, b.Handle, "unaffected-device"), second, b, "second-agent", "unaffected-device", second.Workspace);

        var firstSessions = first.Connection.GetLocalSessionOverview().Select(s => s.Identity.SessionId).ToArray();
        var secondSessions = second.Connection.GetLocalSessionOverview().Select(s => s.Identity.SessionId).ToArray();
        Assert.Contains(a.Id, firstSessions);
        Assert.Contains(a2.Id, firstSessions);
        Assert.DoesNotContain(b.Id, firstSessions);
        Assert.Contains(b.Id, secondSessions);
        Assert.DoesNotContain(a.Id, secondSessions);
        Assert.DoesNotContain(a2.Id, secondSessions);
        Assert.True(first.Connection.IsConnected);
        Assert.True(second.Connection.IsConnected);
        Assert.Equal(0, Volatile.Read(ref firstDisconnects));
    }

    [Fact]
    public async Task Missing_foreign_ambiguous_and_cross_bound_targets_never_dispatch_to_either_agent()
    {
        using var app = new ServerFixture();
        using var owner = await app.Admin();
        var firstProbe = new RouteProbe("first-agent");
        var secondProbe = new RouteProbe("second-agent");
        await using var first = await TaskAgentPeer.ConnectAsync(app, owner, firstProbe);
        await using var second = await TaskAgentPeer.ConnectAsync(app, owner, secondProbe);
        await UpdateDeviceAsync(owner, first.DeviceId, "Private Alpha");
        await UpdateDeviceAsync(owner, second.DeviceId, "Private Beta");
        using var account = await GrantAsync(app, owner, "@all");
        var a = await OpenAsync(account, first.DeviceId, "Bound to first device");

        using var otherOwner = await OtherOwnerAsync(app, owner);
        var foreign = await EnrollAsync(otherOwner, "Foreign device");
        var visible = Body(await CallAsync(account, "jarvis__list_devices", new { })).GetProperty("devices");
        Assert.DoesNotContain(visible.EnumerateArray(), device => device.GetProperty("id").GetString() == foreign);
        Assert.DoesNotContain("Foreign device", visible.GetRawText(), StringComparison.Ordinal);

        Rejected(await CallAsync(account, ProbeName, new { marker = "missing-selector" }));
        Rejected(await CallAsync(account, ProbeName, new { _jarvis = new { device = "not-an-enrolled-device" }, marker = "unknown" }));
        Rejected(await CallAsync(account, ProbeName, new { _jarvis = new { device = foreign }, marker = "foreign-id" }));
        Rejected(await CallAsync(account, ProbeName, new { _jarvis = new { device = "Foreign device" }, marker = "foreign-name" }));
        Rejected(await CallAsync(account, ProbeName, new
        {
            _jarvis = new { device = second.DeviceId, sessionHandle = a.Handle }, marker = "cross-bound"
        }));
        using var otherAccount = await GrantAsync(app, otherOwner, "@all");
        Rejected(await CallAsync(otherAccount, ProbeName, new
        {
            _jarvis = new { sessionHandle = a.Handle }, marker = "copied-from-another-owner"
        }));

        // An offline duplicate is still ambiguous; routing must not silently pick the connected namesake.
        var duplicate = await EnrollAsync(owner, "Private Alpha");
        Rejected(await CallAsync(account, ProbeName, new { _jarvis = new { device = "PRIVATE ALPHA" }, marker = "ambiguous" }));
        Assert.Empty(firstProbe.Calls);
        Assert.Empty(secondProbe.Calls);

        using var singleDevice = await GrantAsync(app, owner, first.DeviceId);
        Rejected(await CallAsync(singleDevice, ProbeName, new { _jarvis = new { device = second.DeviceId }, marker = "widen-single-grant" }));
        Assert.Empty(firstProbe.Calls);
        Assert.Empty(secondProbe.Calls);
        AssertRoute(await ProbeAsync(account, a.Handle, "still-first"), first, a, "first-agent", "still-first", first.Workspace);
        var b = await OpenAsync(account, second.DeviceId, "Still second device");
        AssertRoute(await ProbeAsync(account, b.Handle, "still-second"), second, b, "second-agent", "still-second", second.Workspace);
        Assert.NotEqual(first.DeviceId, duplicate);
    }

    [Fact]
    public async Task Disabling_one_device_revokes_its_handle_without_disconnecting_the_other_device()
    {
        using var app = new ServerFixture();
        using var owner = await app.Admin();
        var firstProbe = new RouteProbe("first-agent");
        var secondProbe = new RouteProbe("second-agent");
        await using var first = await TaskAgentPeer.ConnectAsync(app, owner, firstProbe);
        await using var second = await TaskAgentPeer.ConnectAsync(app, owner, secondProbe);
        var secondDisconnects = 0;
        second.Connection.ConnectionChanged += online => { if (!online) Interlocked.Increment(ref secondDisconnects); };
        using var firstChat = await GrantAsync(app, owner, "@all");
        using var secondChat = await AnotherChatAsync(app, firstChat.DefaultRequestHeaders.Authorization!);
        var a = await OpenAsync(firstChat, first.DeviceId, "First device before disable");
        var b = await OpenAsync(secondChat, second.DeviceId, "Second device before disable");
        var before = await ProbeAsync(firstChat, a.Handle, "before-disable");
        var ownerId = before.GetProperty("ownerId").GetString()!;
        await UpdateDeviceAsync(owner, first.DeviceId, "Disabled first device", enabled: false);
        var router = app.Services.GetRequiredService<IAgentRouter>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (first.Connection.IsConnected || router.IsOnline(ownerId, first.DeviceId))
            await Task.Delay(20, timeout.Token);

        var callsBeforeReject = firstProbe.Calls.Count;
        Rejected(await CallAsync(firstChat, ProbeName, new { _jarvis = new { sessionHandle = a.Handle }, marker = "disabled-handle" }));
        Rejected(await CallAsync(firstChat, ProbeName, new { _jarvis = new { device = first.DeviceId }, marker = "disabled-id" }));
        var devices = Body(await CallAsync(secondChat, "jarvis__list_devices", new { })).GetProperty("devices").EnumerateArray().ToArray();
        var available = Assert.Single(devices);
        Assert.Equal(second.DeviceId, available.GetProperty("id").GetString());
        Assert.True(available.GetProperty("online").GetBoolean());
        AssertRoute(await ProbeAsync(secondChat, b.Handle, "after-other-device-disabled"), second, b,
            "second-agent", "after-other-device-disabled", second.Workspace);
        Assert.Equal(callsBeforeReject, firstProbe.Calls.Count);
        Assert.True(second.Connection.IsConnected);
        Assert.True(router.IsOnline(ownerId, second.DeviceId));
        Assert.Equal(0, Volatile.Read(ref secondDisconnects));
    }

    [Fact]
    public async Task Heterogeneous_catalogs_keep_live_schemas_and_target_only_tools_on_their_own_device()
    {
        using var app = new ServerFixture();
        using var owner = await app.Admin();
        var alpha = new SchemaVariantProbe("first-agent", "alpha", "string");
        var beta = new SchemaVariantProbe("second-agent", "beta", "integer");
        await using var first = await TaskAgentPeer.ConnectAsync(app, owner, alpha);
        await using var second = await TaskAgentPeer.ConnectAsync(app, owner, beta);
        using var account = await GrantAsync(app, owner, "@all");
        var a = await OpenAsync(account, first.DeviceId, "Alpha schema chat");
        var b = await OpenAsync(account, second.DeviceId, "Beta schema chat");

        var listed = await RpcAsync(account, "tools/list", new { });
        Assert.DoesNotContain(listed.GetProperty("result").GetProperty("tools").EnumerateArray(),
            tool => tool.GetProperty("name").GetString() == alpha.Descriptor.Name);
        var firstSearch = Body(await CallAsync(account, "jarvis__tool_search", new
        {
            _jarvis = new { sessionHandle = a.Handle }, query = alpha.Descriptor.Id
        }));
        var secondSearch = Body(await CallAsync(account, "jarvis__tool_search", new
        {
            _jarvis = new { sessionHandle = b.Handle }, query = beta.Descriptor.Id
        }));
        var alphaSchema = Assert.Single(firstSearch.GetProperty("tools").EnumerateArray()).GetProperty("inputSchema");
        var betaSchema = Assert.Single(secondSearch.GetProperty("tools").EnumerateArray()).GetProperty("inputSchema");
        Assert.Equal("string", alphaSchema.GetProperty("properties").GetProperty("alpha").GetProperty("type").GetString());
        Assert.False(alphaSchema.GetProperty("properties").TryGetProperty("beta", out _));
        Assert.Equal("integer", betaSchema.GetProperty("properties").GetProperty("beta").GetProperty("type").GetString());
        Assert.False(betaSchema.GetProperty("properties").TryGetProperty("alpha", out _));

        // A shared public alias cannot bypass the selected Agent's incompatible schema.
        Rejected(await CallAsync(account, beta.Descriptor.Name, new
        {
            _jarvis = new { sessionHandle = b.Handle }, beta = 37
        }));
        Rejected(await CallAsync(account, alpha.Descriptor.Name, new
        {
            _jarvis = new { sessionHandle = b.Handle }, alpha = "wrong-device-schema"
        }));
        Rejected(await CallAsync(account, "jarvis__tool_call", new
        {
            _jarvis = new { sessionHandle = b.Handle }, toolId = alpha.Descriptor.Id,
            arguments = new { alpha = "wrong-nested-schema" }
        }));
        Assert.Empty(alpha.Calls);
        Assert.Empty(beta.Calls);

        var firstResult = Body(await CallAsync(account, "jarvis__tool_call", new
        {
            _jarvis = new { device = first.DeviceId, sessionHandle = a.Handle }, toolId = alpha.Descriptor.Id,
            arguments = new { alpha = "alpha-only-value" }
        }));
        var secondResult = Body(await CallAsync(account, "jarvis__tool_call", new
        {
            _jarvis = new { device = second.DeviceId, sessionHandle = b.Handle }, toolId = beta.Descriptor.Id,
            arguments = new { beta = 37 }
        }));
        Assert.Equal("first-agent", firstResult.GetProperty("source").GetString());
        Assert.Equal(first.DeviceId, firstResult.GetProperty("agentDeviceId").GetString());
        Assert.Equal("alpha-only-value", firstResult.GetProperty("value").GetString());
        Assert.Equal("second-agent", secondResult.GetProperty("source").GetString());
        Assert.Equal(second.DeviceId, secondResult.GetProperty("agentDeviceId").GetString());
        Assert.Equal(37, secondResult.GetProperty("value").GetInt32());
        Assert.Single(alpha.Calls);
        Assert.Single(beta.Calls);

        var exclusive = new SchemaVariantProbe("first-agent", "exclusive", "string", "test.first_device_only", "test__first_device_only");
        first.Connection.ApplyPluginCatalog(new PluginCatalogSnapshot([], new Dictionary<string, IAgentTool>
        {
            [exclusive.Descriptor.Id] = exclusive
        }, new Dictionary<string, IReadOnlyList<string>>()));
        await WaitForCapabilityAsync(app, first.DeviceId, exclusive.Descriptor.Id);

        var absent = Body(await CallAsync(account, "jarvis__tool_search", new
        {
            _jarvis = new { sessionHandle = b.Handle }, query = exclusive.Descriptor.Id
        }));
        Assert.Empty(absent.GetProperty("tools").EnumerateArray());
        Rejected(await CallAsync(account, "jarvis__tool_call", new
        {
            _jarvis = new { sessionHandle = b.Handle }, toolId = exclusive.Descriptor.Id,
            arguments = new { exclusive = "must-never-reach-first-agent" }
        }));
        Assert.Empty(exclusive.Calls);
        var exclusiveResult = Body(await CallAsync(account, "jarvis__tool_call", new
        {
            _jarvis = new { sessionHandle = a.Handle }, toolId = exclusive.Descriptor.Id,
            arguments = new { exclusive = "only-on-first" }
        }));
        Assert.Equal(first.DeviceId, exclusiveResult.GetProperty("agentDeviceId").GetString());
        Assert.Equal("only-on-first", exclusiveResult.GetProperty("value").GetString());
        Assert.Single(exclusive.Calls);
    }

    private static async Task WaitForCapabilityAsync(ServerFixture app, string deviceId, string toolId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var json = await db.Devices.AsNoTracking().Where(d => d.Id == deviceId)
                .Select(d => d.CapabilitiesJson).SingleAsync(timeout.Token);
            if ((JsonSerializer.Deserialize<ToolDescriptor[]>(json, WireJson.Options) ?? []).Any(tool => tool.Id == toolId)) return;
            await Task.Delay(25, timeout.Token);
        }
    }

    private static async Task<HttpClient> GrantAsync(ServerFixture app, HttpClient owner, string selection)
    {
        var client = app.Client();
        try
        {
            using var registered = await client.PostAsJsonAsync("/connect/register", new
            {
                redirect_uris = new[] { Callback }, token_endpoint_auth_method = "none"
            });
            registered.EnsureSuccessStatusCode();
            var clientId = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("client_id").GetString()!;
            var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var authorize = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
            {
                ["client_id"] = clientId, ["redirect_uri"] = Callback, ["response_type"] = "code", ["scope"] = "mcp:tools",
                ["resource"] = Resource, ["state"] = "multi-device-fixture", ["code_challenge"] = challenge, ["code_challenge_method"] = "S256"
            });
            var html = await owner.GetStringAsync(authorize);
            var action = Regex.Match(html, "<form method=\"post\" action=\"([^\"]+)\"");
            Assert.True(action.Success);
            var form = Regex.Matches(html, "<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]*)\">")
                .ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
            form["deviceId"] = selection;
            form["decision"] = "allow";
            owner.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            using var accepted = await owner.PostAsync(WebUtility.HtmlDecode(action.Groups[1].Value), new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
            var code = QueryHelpers.ParseQuery(accepted.Headers.Location!.Query)["code"].ToString();
            Assert.NotEmpty(code);
            using var exchanged = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = clientId, ["redirect_uri"] = Callback,
                ["code"] = code, ["code_verifier"] = verifier, ["resource"] = Resource
            }));
            exchanged.EnsureSuccessStatusCode();
            var token = await exchanged.Content.ReadFromJsonAsync<JsonElement>();
            client.DefaultRequestHeaders.Authorization = new("Bearer", token.GetProperty("access_token").GetString());
            await InitializeAsync(client);
            await ServerFixture.Csrf(owner);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task<HttpClient> AnotherChatAsync(ServerFixture app, AuthenticationHeaderValue authorization)
    {
        var client = app.Client();
        try
        {
            client.DefaultRequestHeaders.Authorization = authorization;
            await InitializeAsync(client);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task InitializeAsync(HttpClient client)
    {
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        await RpcAsync(client, "initialize", new
        {
            protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "multi-device-test", version = "1" }
        });
        client.DefaultRequestHeaders.Add("MCP-Protocol-Version", "2025-11-25");
    }

    private static async Task<JsonElement> SessionOpenSchemaAsync(HttpClient client)
    {
        var listed = await RpcAsync(client, "tools/list", new { });
        return listed.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Single(tool => tool.GetProperty("name").GetString() == "session__open").GetProperty("inputSchema");
    }

    private static Task<ChatSession> OpenAsync(HttpClient client, string device, string label) =>
        OpenAsync(client, new { _jarvis = new { device }, label });

    private static async Task<ChatSession> OpenAsync(HttpClient client, object arguments)
    {
        var opened = Body(await CallAsync(client, "session__open", arguments));
        return new(opened.GetProperty("sessionId").GetString()!, opened.GetProperty("sessionHandle").GetString()!,
            opened.GetProperty("deviceId").GetString()!);
    }

    private static async Task<JsonElement> ProbeAsync(HttpClient client, string handle, string marker) =>
        Body(await CallAsync(client, ProbeName, new { _jarvis = new { sessionHandle = handle }, marker }));

    private static async Task<JsonElement> CallAsync(HttpClient client, string name, object arguments) =>
        (await RpcAsync(client, "tools/call", new { name, arguments })).GetProperty("result").Clone();

    private static async Task<JsonElement> RpcAsync(HttpClient client, string method, object parameters)
    {
        using var response = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = Guid.NewGuid().ToString("N"), method, @params = parameters });
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var ids))
        {
            client.DefaultRequestHeaders.Remove("Mcp-Session-Id");
            client.DefaultRequestHeaders.Add("Mcp-Session-Id", ids.Single());
        }
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        var body = JsonSerializer.Deserialize<JsonElement>(text.TrimStart().StartsWith('{')
            ? text : text.Split('\n').Last(line => line.StartsWith("data: ", StringComparison.Ordinal))[6..]);
        Assert.False(body.TryGetProperty("error", out _), body.GetRawText());
        return body;
    }

    private static JsonElement Body(JsonElement result)
    {
        Succeeded(result);
        return JsonSerializer.Deserialize<JsonElement>(result.GetProperty("content")[0].GetProperty("text").GetString()!);
    }

    private static void Succeeded(JsonElement result) =>
        Assert.False(result.TryGetProperty("isError", out var error) && error.GetBoolean(), result.GetRawText());

    private static void Rejected(JsonElement result) => Assert.True(result.GetProperty("isError").GetBoolean(), result.GetRawText());

    private static void AssertRoute(JsonElement result, TaskAgentPeer peer, ChatSession session, string source, string marker, string workspace)
    {
        Assert.Equal(source, result.GetProperty("source").GetString());
        Assert.Equal(marker, result.GetProperty("marker").GetString());
        Assert.Equal(peer.DeviceId, result.GetProperty("agentDeviceId").GetString());
        Assert.Equal(session.Id, result.GetProperty("sessionId").GetString());
        Assert.Equal(Path.GetFullPath(workspace), Path.GetFullPath(result.GetProperty("workspace").GetString()!));
        Assert.False(result.GetProperty("receivedPrivateMetadata").GetBoolean());
    }

    private static async Task UpdateDeviceAsync(HttpClient owner, string id, string name, bool enabled = true)
    {
        await ServerFixture.Csrf(owner);
        var listed = await owner.GetFromJsonAsync<JsonElement>("/api/devices");
        var device = listed.EnumerateArray().Single(item => item.GetProperty("id").GetString() == id);
        using var updated = await owner.PutAsJsonAsync("/api/devices/" + id,
            new { name, enabled, revision = device.GetProperty("revision").GetString() });
        updated.EnsureSuccessStatusCode();
    }

    private static async Task<string> EnrollAsync(HttpClient owner, string name)
    {
        await ServerFixture.Csrf(owner);
        using var response = await owner.PostAsJsonAsync("/api/devices", new { name });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deviceId").GetString()!;
    }

    private static async Task<HttpClient> OtherOwnerAsync(ServerFixture app, HttpClient admin)
    {
        const string email = "other-device-owner@example.test";
        await ServerFixture.Csrf(admin);
        using var created = await admin.PostAsJsonAsync("/api/admin/users", new
        {
            email, displayName = "Other device owner", password = ServerFixture.Password, role = "user", status = "active"
        });
        created.EnsureSuccessStatusCode();
        var member = app.Client();
        try
        {
            await ServerFixture.Csrf(member);
            using var login = await member.PostAsJsonAsync("/api/auth/login", new { email, password = ServerFixture.Password });
            login.EnsureSuccessStatusCode();
            await ServerFixture.Csrf(member);
            return member;
        }
        catch { member.Dispose(); throw; }
    }

    private sealed record ChatSession(string Id, string Handle, string DeviceId);

    private sealed class OverlappingCalls
    {
        private int _entered;
        private readonly TaskCompletionSource _bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Entered => Volatile.Read(ref _entered);
        public async Task EnterAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref _entered) == 2) _bothEntered.TrySetResult();
            await _bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        }
    }

    private sealed class RouteProbe(string source, OverlappingCalls? overlap = null) : IAgentTool
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public ToolDescriptor Descriptor { get; } = new("test.multi_device_route", ProbeName, "test", "Return synthetic routing context",
            WireJson.Element(new
            {
                type = "object", additionalProperties = false, required = new[] { "marker" },
                properties = new { marker = new { type = "string", minLength = 1 } }
            }), true);

        public async Task<ToolReply> ExecuteAsync(JsonElement arguments, AgentExecutionContext context, CancellationToken ct)
        {
            var marker = arguments.GetProperty("marker").GetString()!;
            Calls.Enqueue(marker);
            if (overlap is not null && marker.StartsWith("overlap:", StringComparison.Ordinal)) await overlap.EnterAsync(ct);
            return new(JsonSerializer.Serialize(new
            {
                source, marker, context.OwnerId, context.AgentDeviceId, context.SessionId, context.Workspace,
                receivedPrivateMetadata = arguments.TryGetProperty("_jarvis", out _)
            }, WireJson.Options));
        }
    }

    private sealed class SchemaVariantProbe(string source, string field, string type,
        string id = "test.multi_device_schema", string name = "test__multi_device_schema") : IAgentTool
    {
        public ConcurrentQueue<JsonElement> Calls { get; } = new();
        public ToolDescriptor Descriptor { get; } = new(id, name, "test", "Return a device-specific synthetic payload",
            WireJson.Element(new
            {
                type = "object", additionalProperties = false, required = new[] { field },
                properties = new Dictionary<string, object> { [field] = new { type } }
            }), true);

        public Task<ToolReply> ExecuteAsync(JsonElement arguments, AgentExecutionContext context, CancellationToken ct)
        {
            Calls.Enqueue(arguments.Clone());
            return Task.FromResult(new ToolReply(JsonSerializer.Serialize(new
            {
                source, context.AgentDeviceId, value = arguments.GetProperty(field)
            }, WireJson.Options)));
        }
    }
}
