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
                new { action = "wait_for", condition = new { type = "element", target = new { name = "applied:" + text } }, timeout_ms = 3000 },
                // Wheel input travels another path through Windows; Jarvis' own notches must not read as the user's.
                new { action = "scroll", target = new { automation_id = "Items" }, scroll_direction = "down", scroll_amount = 3 },
                new { action = "scroll", target = new { automation_id = "Items" }, scroll_direction = "up", scroll_amount = 3 }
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

    private async Task<JsonElement> ObserveForCoordinates(CodexComputerUseTool tool, TestUiWindow window) =>
        Json(await tool.ExecuteAsync(WireJson.Element(new { action = "get_window_state", window = window.Target, include_text = true, max_image_size = 600 }),
            Context, CancellationToken.None));

    private static (int X, int Y) Center(JsonElement observation, string element)
    {
        var tree = observation.GetProperty("accessibility").GetProperty("tree").GetString()!;
        var match = Regex.Match(tree, Regex.Escape(element) + @" @(-?\d+),(-?\d+),(\d+),(\d+)");
        Assert.True(match.Success, tree);
        return (int.Parse(match.Groups[1].Value) + int.Parse(match.Groups[3].Value) / 2, int.Parse(match.Groups[2].Value) + int.Parse(match.Groups[4].Value) / 2);
    }

    private async Task<ToolReply> ClickAt(CodexComputerUseTool tool, TestUiWindow window, JsonElement observation, object coordinate,
        string? space = null, string? zoomId = null, string returnState = "none") =>
        await tool.ExecuteAsync(WireJson.Element(new Dictionary<string, object?>
        {
            ["action"] = "click",
            ["window"] = window.Target,
            ["observation_id"] = observation.GetProperty("observation_id").GetString(),
            ["screenshot_id"] = observation.GetProperty("screenshot_id").GetString(),
            ["coordinate"] = coordinate,
            ["coordinate_space"] = space,
            ["zoom_id"] = zoomId,
            ["return_state"] = returnState,
            ["max_image_size"] = 600
        }.Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value)), Context, CancellationToken.None);

    [Fact]
    public async Task Coordinate_steps_check_the_spot_and_accept_zoom_and_norm1000()
    {
        if (!Enabled) return;
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        // A new window fades in and paints its first frames; a screenshot taken meanwhile is rightly stale.
        await Task.Delay(800);

        // The button changed after the screenshot: the click is not sent and a current screenshot comes back instead.
        var observed = await ObserveForCoordinates(tool, window);
        var apply = Center(observed, "Button \"Apply\" id=Apply");
        window.Invoke(w =>
        {
            var button = ((System.Windows.Controls.Panel)((System.Windows.Controls.Panel)w.Content).Children[2]).Children[0] as System.Windows.Controls.Button;
            button!.Background = System.Windows.Media.Brushes.OrangeRed;
            button.Content = "Apply now";
            return 0;
        });
        await Task.Delay(400);
        var refused = await ClickAt(tool, window, observed, new[] { apply.X, apply.Y });
        Assert.True(refused.Text.StartsWith('{'), refused.Text);
        var body = Json(refused);
        Assert.True(body.GetProperty("error").GetProperty("code").GetString() == "TARGET_CHANGED", refused.Text);
        Assert.Single(refused.Images!);
        Assert.Equal("idle", window.ReadText("Result"));

        // Planning again from that screenshot works, and the next screenshot marks where the click landed.
        var retry = await ClickAt(tool, window, body.GetProperty("state"), new[] { apply.X, apply.Y }, returnState: "screenshot");
        Assert.False(retry.IsError, retry.Text);
        Assert.Equal("applied:", window.ReadText("Result"));
        Assert.Equal(2, Json(retry).GetProperty("state").GetProperty("screenshot").GetProperty("pointer_marker").GetArrayLength());

        // The 0..1000 grid used by some vision models.
        observed = await ObserveForCoordinates(tool, window);
        var check = Center(observed, "CheckBox \"Enable feature\" id=Enable");
        var shot = observed.GetProperty("screenshot");
        var (width, height) = (shot.GetProperty("width").GetDouble(), shot.GetProperty("height").GetDouble());
        var norm = await ClickAt(tool, window, observed, new[] { Math.Round(check.X * 1000 / width, 1), Math.Round(check.Y * 1000 / height, 1) }, space: "norm1000");
        Assert.False(norm.IsError, norm.Text);
        Assert.Equal("checked", window.ReadText("Enable"));

        // Acting inside a zoom image of the same observation.
        observed = await ObserveForCoordinates(tool, window);
        check = Center(observed, "CheckBox \"Enable feature\" id=Enable");
        var zoom = Json(await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "zoom",
            window = window.Target,
            observation_id = observed.GetProperty("observation_id").GetString(),
            screenshot_id = observed.GetProperty("screenshot_id").GetString(),
            region = new[] { check.X - 20, check.Y - 10, 40, 20 }
        }), Context, CancellationToken.None));
        var image = zoom.GetProperty("image");
        var zoomed = await ClickAt(tool, window, observed, new[] { image.GetProperty("width").GetInt32() / 2, image.GetProperty("height").GetInt32() / 2 },
            zoomId: zoom.GetProperty("zoom_id").GetString());
        Assert.False(zoomed.IsError, zoomed.Text);
        Assert.Equal("unchecked", window.ReadText("Enable"));
    }

    [Fact]
    public async Task Repeating_an_input_that_changes_nothing_is_refused()
    {
        if (!Enabled) return;
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        await Task.Delay(800);
        JsonElement observed = default;
        ToolReply? refused = null;
        var attempts = 0;
        while (attempts < 6 && refused is null)
        {
            attempts++;
            observed = await ObserveForCoordinates(tool, window);
            var shot = observed.GetProperty("screenshot");
            // Empty window background below the controls: clicking it changes nothing.
            var reply = await ClickAt(tool, window, observed, new[] { shot.GetProperty("width").GetInt32() / 2, (int)(shot.GetProperty("height").GetInt32() * 0.93) });
            if (reply.IsError) refused = reply;
            else Assert.Equal("completed", Json(reply).TryGetProperty("status", out var status) ? status.GetString() : "completed");
        }
        Assert.NotNull(refused);
        Assert.StartsWith("REPEAT_NO_EFFECT", refused!.Text);
        Assert.InRange(attempts, 3, 6);
        // Nothing was sent, so the same observation can still be used for something different.
        var different = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "set_value", window = window.Target, observation_id = observed.GetProperty("observation_id").GetString(),
            target = new { automation_id = "Input" }, value = "changed approach"
        }), Context, CancellationToken.None);
        Assert.False(different.IsError, different.Text);
    }

    [Fact]
    public async Task Typing_into_windows_11_notepad_arrives_exactly()
    {
        if (!Enabled) return;
        // Notepad restores its tabs between runs; never touch a Notepad the user already has open.
        if (System.Diagnostics.Process.GetProcessesByName("Notepad").Length > 0) return;
        // Bursts of key events garble Notepad's RichEdit control (measured: 0/3 exact); paced typing must land every character.
        const string sample =
            "The quick brown fox jumps over the lazy dog at 10:45 (v2.3.1). Tiếng Việt có dấu: Hôm nay trời đẹp, " +
            "chúng ta đi uống cà phê ở Hà Nội nhé! Giá 45.000 đồng. Symbols: a+b=c; [x] {y} <z> \"q\" 'r' `t` ~^%&#@ " +
            "C:\\Users\\Public\\notes.txt and emoji 🚀 ✅ end here.";
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe") { UseShellExecute = true })?.Dispose();
        nint handle = 0;
        for (var i = 0; i < 100 && handle == 0; i++)
        {
            await Task.Delay(100);
            handle = FindWindow("Notepad", null);
        }
        if (handle == 0) return;
        using var tool = Tool();
        try
        {
            await Task.Delay(1200);
            var target = new { id = handle.ToInt64() };
            var observed = Json(await tool.ExecuteAsync(WireJson.Element(new { action = "get_window_state", window = target, include_screenshot = false }),
                Context, CancellationToken.None));
            var reply = await tool.ExecuteAsync(WireJson.Element(new
            {
                action = "batch",
                window = target,
                observation_id = observed.GetProperty("observation_id").GetString(),
                actions = new object[] { new { action = "type_text", text = sample, method = "keys" } }
            }), Context, CancellationToken.None);
            Assert.False(reply.IsError, reply.Text);
            var result = Json(reply).GetProperty("results")[0].GetProperty("result");
            Assert.Equal("keys_paced", result.GetProperty("method").GetString());
            Assert.Equal("exact", result.GetProperty("verified").GetString());
        }
        finally
        {
            // Leave nothing for session restore: empty the document, then close it normally.
            if (Jarvis.Agent.Windows.ComputerUse.DesktopWindows.Activate(handle))
            {
                Jarvis.Agent.Windows.ComputerUse.DesktopInput.PressChord(
                    [new Jarvis.Agent.Windows.ComputerUse.KeySpec(0x11, false), new Jarvis.Agent.Windows.ComputerUse.KeySpec(0x41, false)], 0, CancellationToken.None);
                Jarvis.Agent.Windows.ComputerUse.DesktopInput.PressChord([new Jarvis.Agent.Windows.ComputerUse.KeySpec(0x2E, true)], 0, CancellationToken.None);
                await Task.Delay(300);
            }
            _ = GetWindowThreadProcessId(handle, out var pid);
            PostMessage(handle, 0x0010, 0, 0);
            using var notepad = System.Diagnostics.Process.GetProcessById((int)pid);
            if (!notepad.WaitForExit(5000)) notepad.Kill();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string className, string? title);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint handle, uint message, nint wParam, nint lParam);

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
