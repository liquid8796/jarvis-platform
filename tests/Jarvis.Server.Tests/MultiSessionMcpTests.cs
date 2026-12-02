using System.Text.Json;
using System.Net.Http.Json;
using Jarvis.Agent.Core;
using Jarvis.McpServer.Domain;
using Jarvis.McpServer.Infrastructure;
using Jarvis.Protocol;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jarvis.Server.Tests;

public sealed partial class AgentTaskMcpTests
{
    [Fact]
    public async Task Two_oauth_clients_share_an_agent_without_sharing_workspace_tasks_or_mailbox()
    {
        using var app = new ServerFixture(); using var admin = await app.Admin();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin, new SessionContextProbe());
        using var first = await GrantAsync(app, admin, peer.DeviceId);
        using var second = await GrantAsync(app, admin, peer.DeviceId);
        var listed = await RpcAsync(first, "tools/list", new { });
        var published = listed.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()).ToArray();
        Assert.Contains("session__stop_work", published);
        Assert.DoesNotContain("session__close", published);
        var a = ParseText(await RawSessionCall(first, "session__open", new { label = "Laptop chat" }));
        var b = ParseText(await RawSessionCall(second, "session__open", new { label = "Phone chat" }));
        var ha = a.GetProperty("sessionHandle").GetString()!;
        var hb = b.GetProperty("sessionHandle").GetString()!;
        var sa = a.GetProperty("sessionId").GetString()!;
        var sb = b.GetProperty("sessionId").GetString()!;
        Assert.NotEqual(sa, sb);
        Assert.NotEqual(ha, hb);
        var turnTwoWithoutHandle = await RawSessionCall(first, "test__session_context", new { });
        Assert.False(turnTwoWithoutHandle.GetProperty("isError").GetBoolean(), turnTwoWithoutHandle.GetRawText());
        var sessionless = ParseText(turnTwoWithoutHandle);
        Assert.StartsWith("js_", sessionless.GetProperty("sessionId").GetString(), StringComparison.Ordinal);
        Assert.NotEqual(sa, sessionless.GetProperty("sessionId").GetString());
        Assert.Equal(peer.Workspace, sessionless.GetProperty("workspace").GetString());
        Assert.Equal(a.GetProperty("deviceId").GetString(), sessionless.GetProperty("agentDeviceId").GetString());
        var clear = await RawSessionCall(first, "workspace__set", new { _jarvis = new { sessionHandle = ha }, path = (string?)null, expectedRevision = 0 });
        Assert.False(clear.GetProperty("isError").GetBoolean(), clear.GetRawText());
        var ca = ParseText(await RawSessionCall(first, "test__session_context", new { _jarvis = new { sessionHandle = ha } }));
        var cb = ParseText(await RawSessionCall(second, "test__session_context", new { _jarvis = new { sessionHandle = hb } }));
        Assert.Empty(ca.GetProperty("workspace").GetString()!);
        Assert.Equal(peer.Workspace, cb.GetProperty("workspace").GetString());
        Assert.Equal(sa, ca.GetProperty("sessionId").GetString());
        Assert.Equal(sb, cb.GetProperty("sessionId").GetString());
        var selected = Path.Combine(app.Root, "prompt-selected-workspace"); Directory.CreateDirectory(selected);
        var selection = await RawSessionCall(first, "workspace__set", new { _jarvis = new { sessionHandle = ha }, path = selected, expectedRevision = 1 });
        Assert.False(selection.GetProperty("isError").GetBoolean(), selection.GetRawText());
        var conflict = await RawSessionCall(first, "workspace__set", new { _jarvis = new { sessionHandle = ha }, path = peer.Workspace, expectedRevision = 1 });
        Assert.Contains("WORKSPACE_REVISION_CONFLICT", conflict.GetRawText());
        var sent = await RawSessionCall(first, "session__send_message", new { _jarvis = new { sessionHandle = ha }, targetSessionId = sb, text = "Build ready; coordination data only." });
        Assert.False(sent.GetProperty("isError").GetBoolean(), sent.GetRawText());
        var events = await RawSessionCall(second, "session__read_events", new { _jarvis = new { sessionHandle = hb } });
        Assert.Contains("Build ready", ParseText(events).GetRawText());
        var metadata = await RawSessionCall(second, "session__list", new { _jarvis = new { sessionHandle = hb } });
        Assert.DoesNotContain("sessionHandle", ParseText(metadata).GetRawText(), StringComparison.Ordinal);
        Assert.Contains(sa, ParseText(metadata).GetRawText());
        var created = await RawSessionCall(first, "agent_task_create", new { _jarvis = new { sessionHandle = ha }, goal = "Owned session task" });
        Assert.False(created.GetProperty("isError").GetBoolean(), created.GetRawText());
        var taskId = ParseText(created).GetProperty("task").GetProperty("taskId").GetString()!;
        var foreign = await RawSessionCall(second, "agent_task_get", new { _jarvis = new { sessionHandle = hb }, taskId });
        Assert.True(foreign.GetProperty("isError").GetBoolean());
        Assert.Contains("not_found", foreign.GetRawText());
        var stopped = await RawSessionCall(first, "session__stop_work", new { _jarvis = new { sessionHandle = ha } });
        Assert.False(stopped.GetProperty("isError").GetBoolean(), stopped.GetRawText());
        Assert.False((await RawSessionCall(first, "session__get", new { _jarvis = new { sessionHandle = ha } })).GetProperty("isError").GetBoolean());
        Assert.False((await RawSessionCall(first, "session__open", new { _jarvis = new { sessionHandle = ha } })).GetProperty("isError").GetBoolean());
        var closed = await RawSessionCall(first, "session__close", new { _jarvis = new { sessionHandle = ha } });
        Assert.False(closed.GetProperty("isError").GetBoolean(), closed.GetRawText());
        var resumedClosed = await RawSessionCall(first, "session__open", new { _jarvis = new { sessionHandle = ha } });
        Assert.Contains("SESSION_CLOSED", resumedClosed.GetRawText());
        Assert.False((await RawSessionCall(second, "session__get", new { _jarvis = new { sessionHandle = hb } })).GetProperty("isError").GetBoolean());
        Assert.Equal("CANCELLED", (await peer.TerminalAsync(admin, taskId)).Status);
        var missingTaskSession = await RawSessionCall(first, "agent_task_get", new { taskId });
        AssertOutputMatches(listed, "agent_task_get", missingTaskSession);
        AssertOutputMatches(listed, "agent_task_create", created);
        AssertOutputMatches(listed, "agent_task_get", foreign);
        AssertOutputMatches(listed, "session__open", await RawSessionCall(second, "session__open", new { _jarvis = new { sessionHandle = hb } }));
    }

    [Fact]
    public async Task Sessionless_task_lifecycle_survives_later_calls_without_a_handle()
    {
        using var app = new ServerFixture(); using var admin = await app.Admin();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin, new SessionContextProbe());
        using var client = await GrantAsync(app, admin, peer.DeviceId);
        var created = await RawSessionCall(client, "agent_task_create", new { goal = "Sessionless continuity task" });
        Assert.False(created.GetProperty("isError").GetBoolean(), created.GetRawText());
        var taskId = ParseText(created).GetProperty("task").GetProperty("taskId").GetString()!;
        var later = await RawSessionCall(client, "agent_task_get", new { taskId });
        Assert.False(later.GetProperty("isError").GetBoolean(), later.GetRawText());
        Assert.Equal(taskId, ParseText(later).GetProperty("task").GetProperty("taskId").GetString());
        using var otherTransport = await GrantAsync(app, admin, peer.DeviceId);
        var crossRead = await RawSessionCall(otherTransport, "agent_task_get", new { taskId });
        Assert.True(crossRead.GetProperty("isError").GetBoolean(), crossRead.GetRawText());
    }

    [Fact]
    public async Task Stateless_transport_requires_a_handle_for_owned_work_but_can_open_and_use_one()
    {
        using var app = new ServerFixture(); using var admin = await app.Admin();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin, new SessionContextProbe());
        using var stateful = await GrantAsync(app, admin, peer.DeviceId);
        using var client = app.Client();
        client.DefaultRequestHeaders.Authorization = stateful.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        const string protocol = "2026-07-28";
        async Task<JsonElement> Call(string name, object args)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp");
            req.Headers.Add("MCP-Protocol-Version", protocol);
            req.Headers.Add("Mcp-Method", "tools/call");
            req.Headers.Add("Mcp-Name", name);
            req.Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/call",
                @params = new { name, arguments = args, _meta = new Dictionary<string, object>
                {
                    ["io.modelcontextprotocol/protocolVersion"] = protocol,
                    ["io.modelcontextprotocol/clientCapabilities"] = new { },
                    ["io.modelcontextprotocol/clientInfo"] = new { name = "test", version = "1" }
                } } });
            using var response = await client.SendAsync(req);
            var raw = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, raw);
            var json = raw.TrimStart().StartsWith('{') ? raw : raw.Split('\n').Last(l => l.StartsWith("data: "))[6..];
            return JsonSerializer.Deserialize<JsonElement>(json).GetProperty("result");
        }
        var denied = await Call("agent_task_get", new { taskId = Guid.NewGuid().ToString("N") });
        Assert.True(denied.GetProperty("isError").GetBoolean());
        Assert.Contains("SESSION_REQUIRED", denied.ToString());
        var opened = ParseText(await Call("session__open", new { label = "stateless client" }));
        var probe = ParseText(await Call("test__session_context", new { _jarvis = new { sessionHandle = opened.GetProperty("sessionHandle").GetString() } }));
        Assert.Equal(opened.GetProperty("sessionId").GetString(), probe.GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task Ending_a_transport_closes_only_its_implicit_session()
    {
        using var app = new ServerFixture(); using var admin = await app.Admin();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin, new SessionContextProbe());
        using var client = await GrantAsync(app, admin, peer.DeviceId);
        using var other = await GrantAsync(app, admin, peer.DeviceId);
        var durable = ParseText(await RawSessionCall(client, "session__open", new { label = "Persistent chat" }));
        var first = ParseText(await RawSessionCall(client, "test__session_context", new { })).GetProperty("sessionId").GetString()!;
        var second = ParseText(await RawSessionCall(other, "test__session_context", new { })).GetProperty("sessionId").GetString()!;
        using var delete = await client.DeleteAsync("/mcp");
        delete.EnsureSuccessStatusCode();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (peer.Connection.GetLocalSessionOverview().Single(s => s.Identity.SessionId == first).Session.ClosedAt is null)
            await Task.Delay(20, timeout.Token);
        var continuing = ParseText(await RawSessionCall(other, "test__session_context", new { }));
        Assert.Equal(second, continuing.GetProperty("sessionId").GetString());
        var resumed = ParseText(await RawSessionCall(other, "session__get",
            new { _jarvis = new { sessionHandle = durable.GetProperty("sessionHandle").GetString() } }));
        Assert.Equal(durable.GetProperty("sessionId").GetString(), resumed.GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task Missing_explicit_session_context_is_audited_before_dispatch()
    {
        using var app = new ServerFixture(); using var admin = await app.Admin();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin, new SessionContextProbe());
        using var client = await GrantAsync(app, admin, peer.DeviceId);
        var rejected = await RawSessionCall(client, "workspace__get", new { });
        Assert.True(rejected.GetProperty("isError").GetBoolean());
        Assert.Contains("SESSION_REQUIRED", rejected.GetRawText(), StringComparison.Ordinal);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var auditEntry = await db.Audit.SingleAsync(a => a.Action == "tool.workspace__get");
        Assert.Equal("rejected:SESSION_REQUIRED", auditEntry.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(auditEntry.CorrelationId));
    }

    [Fact]
    public async Task Agent_list_delete_removes_local_history_and_revokes_the_existing_server_handle()
    {
        using var app = new ServerFixture(); using var admin = await app.Admin();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin, new SessionContextProbe());
        using var client = await GrantAsync(app, admin, peer.DeviceId);
        var opened = ParseText(await RawSessionCall(client, "session__open", new { label = "Delete from Agent list" }));
        var handle = opened.GetProperty("sessionHandle").GetString()!;
        var sessionId = opened.GetProperty("sessionId").GetString()!;
        var local = peer.Connection.GetLocalSessionOverview().Single(item => item.Identity.SessionId == sessionId);

        app.Services.GetRequiredService<IAgentRouter>().DisconnectDevice(peer.DeviceId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (peer.Connection.IsConnected) await Task.Delay(25, timeout.Token);
        peer.Connection.DeleteSession(local.Identity);
        Assert.DoesNotContain(peer.Connection.GetLocalSessionOverview(), item => item.Identity.SessionId == sessionId);

        while (!peer.Connection.IsConnected) await Task.Delay(25, timeout.Token);
        while (true)
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.ApplicationSessionTombstones.AsNoTracking().AnyAsync(
                row => row.DeviceId == peer.DeviceId && row.SessionId == sessionId, timeout.Token)) break;
            await Task.Delay(50, timeout.Token);
        }

        var revoked = await RawSessionCall(client, "test__session_context",
            new { _jarvis = new { sessionHandle = handle } });
        Assert.True(revoked.GetProperty("isError").GetBoolean(), revoked.GetRawText());
        Assert.Contains("SESSION_DELETED", revoked.GetRawText(), StringComparison.Ordinal);
    }

    private static async Task<JsonElement> RawSessionCall(HttpClient client, string name, object arguments) =>
        (await RpcAsync(client, "tools/call", new { name, arguments })).GetProperty("result").Clone();
    private static JsonElement ParseText(JsonElement result) => JsonSerializer.Deserialize<JsonElement>(result.GetProperty("content")[0].GetProperty("text").GetString()!);
    private sealed class SessionContextProbe : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new("test.session_context", "test__session_context", "test", "Return synthetic session context", WireJson.Element(new { type = "object", additionalProperties = false }), true);
        public Task<ToolReply> ExecuteAsync(JsonElement arguments, AgentExecutionContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new ToolReply(JsonSerializer.Serialize(new { context.Workspace, context.SessionId, context.OwnerId, context.AgentDeviceId }, WireJson.Options)));
    }
}
