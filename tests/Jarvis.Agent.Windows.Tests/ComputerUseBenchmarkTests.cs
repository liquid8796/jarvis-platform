using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Jarvis.Agent.Core;
using Jarvis.Protocol;
using JarvisCode.App.Services;
using Xunit.Abstractions;

namespace Jarvis.Agent.Windows.Tests;

/// <summary>
/// Opt-in latency/payload benchmark for computer_use observations against an out-of-process WPF window, so UI Automation
/// crosses a process boundary as it does with real applications. Set JARVIS_COMPUTER_USE_BENCH=1. It never sends
/// pointer or keyboard input.
/// </summary>
public sealed class ComputerUseBenchmarkTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "jarvis-cu-bench-" + Guid.NewGuid().ToString("N"));

    private sealed class StubTool : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new("computer.stub", "stub", "computer", "", WireJson.Element(new { type = "object" }), true);
        public Task<ToolReply> ExecuteAsync(JsonElement arguments, AgentExecutionContext context, CancellationToken ct) => Task.FromResult(new ToolReply("{}"));
    }

    [Fact]
    public async Task Observation_latency_and_payload()
    {
        if (Environment.GetEnvironmentVariable("JARVIS_COMPUTER_USE_BENCH") != "1") return;
        Directory.CreateDirectory(_root);
        var store = new UiSettingsStore(Path.Combine(_root, "computer-settings.json"));
        store.Current.ComputerUseFullPermissionProvider = () => ToolConsentScope.IsFullPermission;
        store.Current.ComputerUseRequireGrants = true;
        using var tool = new CodexComputerUseTool(store, new StubTool(), new StubTool());
        using var window = ExternalTestWindow.Start(buttons: 400, listItems: 100, width: 1600, height: 1000);
        var context = new AgentExecutionContext(_root, "call", "session") { FullPermission = true };
        output.WriteLine($"description={tool.Descriptor.Description.Length} chars, schema={tool.Descriptor.InputSchema.GetRawText().Length} chars");

        foreach (var (label, includeScreenshot, includeText) in new[]
                 { ("screenshot", true, false), ("accessibility", false, true), ("full", true, true) })
        {
            var timings = new List<double>();
            long text = 0, image = 0;
            for (var run = 0; run < 3; run++)
            {
                var timer = Stopwatch.StartNew();
                var reply = await tool.ExecuteAsync(WireJson.Element(new
                {
                    action = "get_window_state",
                    window = window.Target,
                    include_screenshot = includeScreenshot,
                    include_text = includeText,
                    max_nodes = 500
                }), context, CancellationToken.None);
                timer.Stop();
                Assert.False(reply.IsError, reply.Text);
                timings.Add(timer.Elapsed.TotalMilliseconds);
                text = reply.Text.Length;
                image = reply.Images?.Sum(item => (long)item.Base64.Length) ?? 0;
            }
            timings.Sort();
            output.WriteLine($"{label}: median={timings[1]:F0} ms min={timings[0]:F0} ms text={text} chars image_base64={image} chars");
        }

        // Three UI Automation steps plus a fresh observation in a single round trip.
        var observation = JsonDocument.Parse((await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "get_window_state", window = window.Target, include_screenshot = false
        }), context, CancellationToken.None)).Text).RootElement.GetProperty("observation_id").GetString();
        var batchTimer = Stopwatch.StartNew();
        var batch = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            window = window.Target,
            observation_id = observation,
            actions = new object[]
            {
                new { action = "set_value", target = new { automation_id = "Input" }, value = "benchmark" },
                new { action = "perform_secondary_action", target = new { role = "listitem", name = "Item 3" }, secondary_action = "select" },
                new { action = "wait_for", condition = new { type = "screen", state = "stable", stable_ms = 150 }, timeout_ms = 2000 }
            },
            return_state = "full"
        }), context, CancellationToken.None);
        Assert.False(batch.IsError, batch.Text);
        output.WriteLine($"batch(3 steps + full state): {batchTimer.ElapsedMilliseconds} ms text={batch.Text.Length} chars");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
