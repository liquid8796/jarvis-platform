using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Agent.Core;
using Jarvis.Protocol;
using JarvisCode.App.Services;

namespace Jarvis.Agent.Windows.Tests;

[CollectionDefinition("Desktop input", DisableParallelization = true)]
public sealed class DesktopInputCollection;

/// <summary>
/// Opt-in end-to-end checks with real SendInput, low-level hooks and the layered overlay. Set JARVIS_UI_INPUT_TESTS=1 on an
/// interactive desktop you are not using: the pointer and keyboard are driven inside test windows.
/// </summary>
[Collection("Desktop input")]
public sealed class ComputerUseRealInputTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "jarvis-cu-real-" + Guid.NewGuid().ToString("N"));
    private static bool Enabled => Environment.GetEnvironmentVariable("JARVIS_UI_INPUT_TESTS") == "1";

    private sealed class StubTool : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new("computer.stub", "stub", "computer", "", WireJson.Element(new { type = "object" }), true);
        public Task<ToolReply> ExecuteAsync(JsonElement arguments, AgentExecutionContext context, CancellationToken ct) => Task.FromResult(new ToolReply("{}"));
    }

    private CodexComputerUseTool Tool()
    {
        Directory.CreateDirectory(_root);
        var store = new UiSettingsStore(Path.Combine(_root, "computer-settings.json"));
        store.Current.ComputerUseFullPermissionProvider = () => ToolConsentScope.IsFullPermission;
        store.Current.ComputerUseRequireGrants = true;
        return new CodexComputerUseTool(store, new StubTool(), new StubTool());
    }

    private AgentExecutionContext Context => new(_root, "call", "session-real") { FullPermission = true };

    private static JsonElement Json(ToolReply reply) => JsonDocument.Parse(reply.Text).RootElement.Clone();

    [Fact]
    public async Task Pointer_and_keyboard_input_drive_a_real_window_without_self_interruption()
    {
        if (!Enabled) return;
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        var observed = await tool.ExecuteAsync(WireJson.Element(new { action = "get_window_state", window = window.Target, include_text = true }),
            Context, CancellationToken.None);
        Assert.False(observed.IsError, observed.Text);
        const string text = "Jarvis \U0001F680 v3";
        var batch = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            window = window.Target,
            observation_id = Json(observed).GetProperty("observation_id").GetString(),
            visualize = true,
            actions = new object[]
            {
                new { action = "click", target = new { automation_id = "Input" } },
                new { action = "type_text", text = "hello world" },
                new { action = "press_key", key = "ctrl+a" },
                new { action = "type_text", text },
                new { action = "click", target = new { role = "button", name = "Apply" } },
                new { action = "wait_for", condition = new { type = "element", target = new { name = "applied:" + text } }, timeout_ms = 3000 }
            },
            return_state = "screenshot",
            max_image_size = 600,
            include_text = true
        }), Context, CancellationToken.None);
        Assert.False(batch.IsError, batch.Text);
        Assert.Equal("applied:" + text, window.ReadText("Result"));

        // Coordinate input through a downscaled screenshot: the checkbox centre in image pixels must map back exactly.
        var state = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "get_window_state", window = window.Target, include_text = true, max_image_size = 600
        }), Context, CancellationToken.None);
        var body = Json(state);
        Assert.True(body.GetProperty("screenshot").GetProperty("scale").GetDouble() < 1);
        var tree = body.GetProperty("accessibility").GetProperty("tree").GetString()!;
        var box = Regex.Match(tree, @"CheckBox ""Enable feature"" id=Enable @(-?\d+),(-?\d+),(\d+),(\d+)");
        Assert.True(box.Success, tree);
        var x = int.Parse(box.Groups[1].Value) + 6;
        var y = int.Parse(box.Groups[2].Value) + int.Parse(box.Groups[4].Value) / 2;
        var click = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "click",
            window = window.Target,
            observation_id = body.GetProperty("observation_id").GetString(),
            screenshot_id = body.GetProperty("screenshot_id").GetString(),
            coordinate = new[] { x, y }
        }), Context, CancellationToken.None);
        Assert.False(click.IsError, click.Text);
        Assert.Equal("checked", window.ReadText("Enable"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Foreign_input_interrupts_and_double_escape_stops(bool escape)
    {
        if (!Enabled) return;
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        tool.EmergencyStopRequested += reason => stopped.TrySetResult(reason);
        var observed = await tool.ExecuteAsync(WireJson.Element(new { action = "get_window_state", window = window.Target, include_screenshot = false }),
            Context, CancellationToken.None);
        var run = tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            window = window.Target,
            observation_id = Json(observed).GetProperty("observation_id").GetString(),
            actions = Enumerable.Range(0, 12).Select(_ => (object)new { action = "wait", ms = 300 }).ToArray()
        }), Context, CancellationToken.None);
        // Inject only once the run's monitoring scope is certainly open (setup can take a while on a loaded desktop).
        await Task.Delay(1500);
        if (escape)
        {
            // dwExtraInfo 0: injected, but not by Jarvis, so it is treated like the user's keyboard.
            for (var i = 0; i < 2; i++)
            {
                keybd_event(0x1B, 0, 0, 0);
                keybd_event(0x1B, 0, 2, 0);
                await Task.Delay(80);
            }
        }
        else mouse_event(0x0001, 12, 0, 0, 0);
        var body = Json(await run);
        Assert.True(body.GetProperty("status").GetString() == (escape ? "stopped" : "interrupted_by_user"), body.GetRawText());
        Assert.True(body.GetProperty("completed").GetInt32() < 12);
        if (escape) Assert.Contains("Esc", await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_held_chord_is_released_as_soon_as_the_user_takes_over()
    {
        if (!Enabled) return;
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        var observed = await tool.ExecuteAsync(WireJson.Element(new { action = "get_window_state", window = window.Target, include_screenshot = false }),
            Context, CancellationToken.None);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var run = tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            window = window.Target,
            observation_id = Json(observed).GetProperty("observation_id").GetString(),
            actions = new object[] { new { action = "press_key", key = "shift", hold_ms = 6000 } }
        }), Context, CancellationToken.None);
        await Task.Delay(1500);
        mouse_event(0x0001, 12, 0, 0, 0);
        var body = Json(await run);
        Assert.True(body.GetProperty("status").GetString() == "interrupted_by_user", body.GetRawText());
        Assert.True(timer.ElapsedMilliseconds < 4500, $"The chord stayed held for {timer.ElapsedMilliseconds} ms despite the takeover.");
        Assert.True((GetAsyncKeyState(0x10) & 0x8000) == 0, "Shift is still held down.");
    }

    [Fact]
    public async Task Automation_on_a_background_app_is_not_mistaken_for_the_user()
    {
        if (!Enabled) return;
        // Pattern calls on a background window make UI Automation inject a reserved key (0xB9) before activating it;
        // neither that nor another injected placeholder key may read as the user taking over.
        using var window = ExternalTestWindow.Start(buttons: 4, listItems: 5, width: 700, height: 500);
        using var tool = Tool();
        var observed = await tool.ExecuteAsync(WireJson.Element(new { action = "get_window_state", window = window.Target, include_screenshot = false }),
            Context, CancellationToken.None);
        var run = tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            window = window.Target,
            observation_id = Json(observed).GetProperty("observation_id").GetString(),
            actions = new object[]
            {
                new { action = "set_value", target = new { automation_id = "Input" }, value = "background" },
                new { action = "perform_secondary_action", target = new { role = "listitem", name = "Item 3" }, secondary_action = "select" },
                new { action = "wait", ms = 2500 },
                new { action = "wait", ms = 200 }
            },
            return_state = "none"
        }), Context, CancellationToken.None);
        await Task.Delay(1500);
        keybd_event(0xB9, 0, 0, 0);
        keybd_event(0xB9, 0, 2, 0);
        var body = Json(await run);
        Assert.True(body.GetProperty("status").GetString() == "completed", body.GetRawText());
    }

    [Fact]
    public async Task Overlay_annotations_are_visible_to_the_user_but_excluded_from_capture()
    {
        if (!Enabled) return;
        using var window = ExternalTestWindow.Start(buttons: 4, listItems: 5, width: 700, height: 500);
        using var tool = Tool();
        var observed = Json(await tool.ExecuteAsync(WireJson.Element(new { action = "get_window_state", window = window.Target, include_text = true }),
            Context, CancellationToken.None));
        var bounds = observed.GetProperty("window").GetProperty("bounds").EnumerateArray().Select(value => value.GetInt32()).ToArray();
        var region = new System.Drawing.Rectangle(bounds[0], bounds[1], bounds[2], bounds[3]);
        using var before = Copy(region);
        var annotated = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "annotate",
            window = window.Target,
            observation_id = observed.GetProperty("observation_id").GetString(),
            shapes = new object[]
            {
                new { type = "rect", target = new { role = "button", name = "Apply" }, text = "Click Apply", thickness = 8 },
                new { type = "arrow", coordinate = new[] { 300, 300 }, to = new[] { 60, 110 }, thickness = 8 }
            },
            duration_ms = 6000
        }), Context, CancellationToken.None);
        Assert.False(annotated.IsError, annotated.Text);
        await Task.Delay(400);
        Assert.True(OverlayShown(), "The annotations should be on screen.");
        using var after = Copy(region);
        var differing = 0;
        for (var y = 0; y < before.Height; y += 4)
        for (var x = 0; x < before.Width; x += 4)
            if (before.GetPixel(x, y) != after.GetPixel(x, y)) differing++;
        Assert.True(differing < 40, $"{differing} sampled pixels changed; the overlay leaked into screen capture.");

        // A Jarvis window (here: one owned by this process, like an approval prompt) hides model annotations until it closes.
        using (TestUiWindow.Start())
        {
            await Task.Delay(400);
            Assert.False(OverlayShown(), "Annotations must not stay over a Jarvis window.");
        }
        await Task.Delay(400);
        Assert.True(OverlayShown(), "Annotations should return once the Jarvis window closes.");
        var cleared = await tool.ExecuteAsync(WireJson.Element(new { action = "clear_annotations" }), Context, CancellationToken.None);
        Assert.False(cleared.IsError, cleared.Text);
    }

    private static bool OverlayShown()
    {
        var shown = false;
        EnumWindows((handle, parameter) =>
        {
            var name = new System.Text.StringBuilder(64);
            _ = GetClassName(handle, name, name.Capacity);
            _ = GetWindowThreadProcessId(handle, out var pid);
            if (name.ToString() == "JarvisComputerUseOverlay" && pid == Environment.ProcessId && IsWindowVisible(handle)) shown = true;
            return true;
        }, 0);
        return shown;
    }

    private delegate bool EnumWindowsProc(nint handle, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint handle, System.Text.StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint handle);

    private static System.Drawing.Bitmap Copy(System.Drawing.Rectangle region)
    {
        var bitmap = new System.Drawing.Bitmap(region.Width, region.Height);
        using var graphics = System.Drawing.Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(region.Location, System.Drawing.Point.Empty, region.Size);
        return bitmap;
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, nint extra);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
