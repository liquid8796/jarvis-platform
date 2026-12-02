using System.Net.Http.Json;
using System.Text.Json;
using Jarvis.Agent.Core;
using Jarvis.Protocol;

namespace Jarvis.Server.Tests;

public sealed partial class AgentTaskMcpTests
{
    [Fact]
    public async Task Same_pc_web_and_native_can_dispatch_while_one_agent_tool_is_blocked_before_its_first_await()
    {
        using var app = new ServerFixture();
        using var admin = await app.Admin();
        var tool = new OverlapProbe();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin, tool);
        using var web = await GrantAsync(app, admin, peer.DeviceId);
        using var native = await GrantAsync(app, admin, peer.DeviceId, "http://127.0.0.1:49152/");
        var disconnects = 0;
        peer.Connection.ConnectionChanged += online => { if (!online) Interlocked.Increment(ref disconnects); };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var blocked = CallAsync(web, tool.Descriptor.Name, new { action = "block-synchronously" });
        try
        {
            var webContext = await tool.WebEntered.Task.WaitAsync(deadline.Token);
            var concurrent = await CallAsync(native, tool.Descriptor.Name, new { action = "identify" }).WaitAsync(deadline.Token);
            Assert.False(concurrent.GetProperty("isError").GetBoolean(), concurrent.ToString());
            var nativeSession = concurrent.GetProperty("content")[0].GetProperty("text").GetString();
            Assert.True(AgentSessionRules.IsSessionId(nativeSession));
            Assert.NotEqual(webContext.SessionId, nativeSession);
            Assert.False(blocked.IsCompleted);
        }
        finally
        {
            tool.Finish.TrySetResult();
            await blocked.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.True(peer.Connection.IsConnected);
        Assert.Equal(0, Volatile.Read(ref disconnects));
    }

    [Fact]
    public async Task Same_pc_web_and_native_clients_can_cancel_one_overlapping_request_without_losing_the_other()
    {
        using var app = new ServerFixture();
        using var admin = await app.Admin();
        var tool = new OverlapProbe();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin, tool);
        using var web = await GrantAsync(app, admin, peer.DeviceId, openSession: false);
        using var native = await GrantAsync(app, admin, peer.DeviceId, "http://127.0.0.1:49152/", openSession: false);
        Assert.NotEqual(web.DefaultRequestHeaders.GetValues("Mcp-Session-Id").Single(),
            native.DefaultRequestHeaders.GetValues("Mcp-Session-Id").Single());
        var disconnects = 0;
        peer.Connection.ConnectionChanged += online => { if (!online) Interlocked.Increment(ref disconnects); };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        // Request IDs are local to each client. A cancellation of ID 42 from the web client
        // must not match the native client's ID 42, even on the exact same physical socket.
        using var webRequest = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        Task<HttpResponseMessage> Start(HttpClient client, string action, CancellationToken token) => client.PostAsJsonAsync("/mcp",
            new { jsonrpc = "2.0", id = 42, method = "tools/call", @params = new { name = tool.Descriptor.Name, arguments = new { action } } },
            token);
        var webCall = Start(web, "web", webRequest.Token);
        var nativeCall = Start(native, "native", deadline.Token);
        try
        {
            var first = await tool.WebEntered.Task.WaitAsync(deadline.Token);
            var second = await tool.NativeEntered.Task.WaitAsync(deadline.Token);
            using var cancel = await web.PostAsJsonAsync("/mcp", new
            {
                jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 42, reason = "stop this prompt" }
            }, deadline.Token);
            cancel.EnsureSuccessStatusCode();
            await tool.WebCancellationEntered.Task.WaitAsync(deadline.Token);
            var duringCancellation = await RawSessionCall(native, tool.Descriptor.Name, new { action = "identify" }).WaitAsync(deadline.Token);
            Assert.False(duringCancellation.GetProperty("isError").GetBoolean(), duringCancellation.ToString());
            Assert.Equal(second.SessionId, duringCancellation.GetProperty("content")[0].GetProperty("text").GetString());
            Assert.False(tool.WebCancelled.Task.IsCompleted);
            tool.ReleaseCancellation.TrySetResult();
            await tool.WebCancelled.Task.WaitAsync(deadline.Token);
            Assert.False(nativeCall.IsCompleted);
            tool.Finish.TrySetResult();
            using var nativeResponse = await nativeCall.WaitAsync(deadline.Token);
            nativeResponse.EnsureSuccessStatusCode();
            Assert.Contains("native-finished", await nativeResponse.Content.ReadAsStringAsync(deadline.Token));
            // The server may omit a response to a cancelled request. Close only its HTTP stream.
            webRequest.Cancel();
            try { using var webResponse = await webCall.WaitAsync(deadline.Token); }
            catch (OperationCanceledException) when (webRequest.IsCancellationRequested && !deadline.IsCancellationRequested) { }

            Assert.Equal(peer.Workspace, first.Workspace);
            Assert.Equal(first.Workspace, second.Workspace);
            Assert.True(AgentSessionRules.IsSessionId(first.SessionId));
            Assert.True(AgentSessionRules.IsSessionId(second.SessionId));
            Assert.NotEqual(first.SessionId, second.SessionId);
            Assert.Equal(peer.DeviceId, first.AgentDeviceId);
            Assert.Equal(first.AgentDeviceId, second.AgentDeviceId);
            Assert.Equal(first.OwnerId, second.OwnerId);

            foreach (var (client, context) in new[] { (web, first), (native, second) })
            {
                var followup = await RawSessionCall(client, tool.Descriptor.Name, new { action = "identify" });
                Assert.False(followup.GetProperty("isError").GetBoolean(), followup.ToString());
                Assert.Equal(context.SessionId, followup.GetProperty("content")[0].GetProperty("text").GetString());
            }
            Assert.True(peer.Connection.IsConnected);
            Assert.Equal(0, Volatile.Read(ref disconnects));
        }
        finally
        {
            tool.ReleaseCancellation.TrySetResult();
            tool.Finish.TrySetResult();
        }
    }

    [Fact]
    public async Task Bare_mcp_task_and_process_handles_on_one_pc_cannot_be_used_by_another_oauth_client()
    {
        using var app = new ServerFixture();
        using var admin = await app.Admin();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin);
        using var web = await GrantAsync(app, admin, peer.DeviceId, openSession: false);
        using var native = await GrantAsync(app, admin, peer.DeviceId, "http://localhost:49153/callback", openSession: false);
        var created = await RawSessionCall(web, "agent_task_create", new { goal = "Web-only pending task" });
        Assert.False(created.GetProperty("isError").GetBoolean(), created.ToString());
        var taskId = ParseText(created).GetProperty("task").GetProperty("taskId").GetString()!;
        foreach (var name in new[] { "agent_task_get", "agent_task_cancel" })
        {
            var denied = await RawSessionCall(native, name, new { taskId });
            Assert.True(denied.GetProperty("isError").GetBoolean(), denied.ToString());
            Assert.DoesNotContain("Web-only pending task", denied.GetRawText());
        }
        var ownTask = await RawSessionCall(web, "agent_task_get", new { taskId });
        Assert.Equal("NEEDS_PLAN", ParseText(ownTask).GetProperty("task").GetProperty("status").GetString());

        var cmd = OperatingSystem.IsWindows() ? "Write-Output WEB-READY; Start-Sleep -Seconds 30" : "echo WEB-READY; sleep 30";
        var exec = await RawSessionCall(web, "exec_command", new { cmd, tty = false, yield_time_ms = 50 });
        Assert.False(exec.GetProperty("isError").GetBoolean(), exec.ToString());
        var process = ParseText(exec).GetProperty("session_id").GetInt64();
        var interrupt = new { session_id = process, chars = "\u0003", yield_time_ms = 100 };
        var notOwned = await RawSessionCall(native, "write_stdin", interrupt);
        Assert.True(notOwned.GetProperty("isError").GetBoolean(), notOwned.ToString());
        Assert.Equal(1, peer.Processes.RunningCount);
        var stopped = await RawSessionCall(web, "write_stdin", interrupt);
        Assert.False(stopped.GetProperty("isError").GetBoolean(), stopped.ToString());
        Assert.True(peer.Connection.IsConnected);
    }

    private sealed class OverlapProbe : IAgentTool
    {
        public TaskCompletionSource<AgentExecutionContext> WebEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<AgentExecutionContext> NativeEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WebCancellationEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseCancellation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WebCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ToolDescriptor Descriptor { get; } = new("fixture.overlap", "fixture__overlap", "workflow", "Client isolation fixture",
            WireJson.Element(new { type = "object", properties = new { action = new { type = "string" } }, required = new[] { "action" } }), true);

        public async Task<ToolReply> ExecuteAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
        {
            var action = args.GetProperty("action").GetString();
            if (action == "identify") return new(context.SessionId);
            if (action == "block-synchronously")
            {
                // Some actual desktop/CLI tools execute synchronously before returning their Task.
                WebEntered.TrySetResult(context);
                if (!Finish.Task.Wait(TimeSpan.FromSeconds(15), ct)) throw new TimeoutException("Synchronous fixture was not released.");
                return new("finished");
            }
            if (action == "web")
            {
                // Token callbacks are synchronous. Simulate a tool that takes time to stop its driver.
                using var registration = ct.Register(() =>
                {
                    WebCancellationEntered.TrySetResult();
                    ReleaseCancellation.Task.Wait(TimeSpan.FromSeconds(25));
                    WebCancelled.TrySetResult();
                });
                WebEntered.TrySetResult(context);
                await Task.WhenAny(WebCancelled.Task, Finish.Task);
                ct.ThrowIfCancellationRequested();
            }
            else
            {
                NativeEntered.TrySetResult(context);
                await Finish.Task.WaitAsync(ct);
            }
            return new(action + "-finished");
        }
    }
}
