using Jarvis.Protocol;

namespace Jarvis.Server.Tests;

public sealed partial class AgentTaskMcpTests
{
    [Fact]
    public async Task Trusted_web_and_native_sessions_run_separate_shells_in_the_same_workspace()
    {
        using var app = new ServerFixture();
        using var admin = await app.Admin();
        await using var peer = await TaskAgentPeer.ConnectAsync(app, admin);
        using var web = await GrantAsync(app, admin, peer.DeviceId);
        using var native = await GrantAsync(app, admin, peer.DeviceId, "http://127.0.0.1:49152/");
        peer.Connection.ApplyExecutionSettings(new AgentExecutionSettings
        {
            AllowParallelSessionShells = true, QueueTimeoutSeconds = 3, Revision = 2
        });

        // Each foreground shell must observe the other's marker before it can exit.
        // Serial execution cannot satisfy this barrier, even if calls eventually succeed.
        async Task<string> Run(HttpClient client, string own, string other)
        {
            var cmd = OperatingSystem.IsWindows()
                ? $"Set-Content -LiteralPath '{own}' -Value ready; while (!(Test-Path -LiteralPath '{other}')) {{ Start-Sleep -Milliseconds 25 }}; Write-Output confirmed-{own}"
                : $"echo ready > '{own}'; while [ ! -f '{other}' ]; do sleep 0.025; done; echo confirmed-{own}";
            var result = await CallAsync(client, "exec_command", new { cmd, tty = false, yield_time_ms = 500, workdir = peer.Workspace });
            Assert.False(result.GetProperty("isError").GetBoolean(), result.ToString());
            var snapshot = ParseText(result);
            var output = snapshot.GetProperty("output").GetString() ?? "";
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (snapshot.TryGetProperty("session_id", out var job))
            {
                var next = await CallAsync(client, "write_stdin", new { session_id = job.GetInt64(), chars = "", yield_time_ms = 100 })
                    .WaitAsync(deadline.Token);
                Assert.False(next.GetProperty("isError").GetBoolean(), next.ToString());
                snapshot = ParseText(next);
                output += snapshot.GetProperty("output").GetString();
            }
            Assert.Equal(0, snapshot.GetProperty("exit_code").GetInt32());
            return output;
        }

        var result = await Task.WhenAll(Run(web, "web.ready", "native.ready"), Run(native, "native.ready", "web.ready"))
            .WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains("confirmed-web.ready", result[0]);
        Assert.DoesNotContain("confirmed-native.ready", result[0]);
        Assert.Contains("confirmed-native.ready", result[1]);
        Assert.DoesNotContain("confirmed-web.ready", result[1]);
        Assert.Equal(0, peer.Processes.RunningCount);
        Assert.True(peer.Connection.IsConnected);
    }
}
