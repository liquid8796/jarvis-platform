using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Agent.Core;
using Jarvis.Agent.Windows.ComputerUse;
using Jarvis.Protocol;
using JarvisCode.App.Services;

namespace Jarvis.Agent.Windows.Tests;

public sealed class CodexComputerUseToolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "jarvis-cu-" + Guid.NewGuid().ToString("N"));

    private sealed class StubTool(bool fail = false) : IAgentTool
    {
        public int Calls;
        public ToolDescriptor Descriptor { get; } = new("computer.stub", "stub", "computer", "", WireJson.Element(new { type = "object" }), true);
        public Task<ToolReply> ExecuteAsync(JsonElement arguments, AgentExecutionContext context, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(fail ? ToolReply.Error("The user denied access.") : new ToolReply("{}"));
        }
    }

    internal sealed class FakeOverlay : IComputerUseOverlay
    {
        public bool Available { get; set; } = true;
        public bool ReviewResult { get; set; } = true;
        public List<string> Reviews { get; } = [];
        public List<OverlayShape> Shapes { get; } = [];
        public void Show(string scope, IReadOnlyList<OverlayShape> shapes, int durationMs, bool replace) => Shapes.AddRange(shapes);
        public void Clear(string? scope) { }
        public void Flash(Point at, string? caption) { }
        public bool Review(string message, Rectangle anchor, int durationMs, IUserInputScope input, CancellationToken ct)
        {
            Reviews.Add(message);
            return ReviewResult;
        }
        public void Dispose() { }
    }

    internal sealed class FakeMonitor(UserInterrupt interrupt) : IUserInputMonitor
    {
        public event Action? EmergencyStop;

        public IUserInputScope Begin()
        {
            if (interrupt == UserInterrupt.EmergencyStop) EmergencyStop?.Invoke();
            return new Scope(interrupt);
        }

        private sealed class Scope(UserInterrupt interrupt) : IUserInputScope
        {
            public bool HooksActive => true;
            public UserInterrupt Check() => interrupt;
            public UserInterrupt Settle(CancellationToken ct) => interrupt;
            public bool WaitForUserInput(int milliseconds, CancellationToken ct) => interrupt != UserInterrupt.None;
            public void Dispose() { }
        }
    }

    private CodexComputerUseTool Tool(FakeOverlay? overlay = null, IUserInputMonitor? monitor = null, IAgentTool? requestAccess = null)
    {
        Directory.CreateDirectory(_root);
        var store = new UiSettingsStore(Path.Combine(_root, "computer-settings.json"));
        store.Current.ComputerUseFullPermissionProvider = () => ToolConsentScope.IsFullPermission;
        store.Current.ComputerUseEnabled = true;
        store.Current.ComputerUseRequireGrants = true;
        return new CodexComputerUseTool(store, requestAccess ?? new StubTool(), new StubTool(), overlay ?? new FakeOverlay(),
            monitor ?? NullUserInputMonitor.Instance, reviewMs: 50);
    }

    private AgentExecutionContext Context(bool full = true) => new(_root, "call", "session-a") { FullPermission = full };

    private static JsonElement Json(ToolReply reply) => JsonDocument.Parse(reply.Text).RootElement.Clone();

    private static async Task<JsonElement> Observe(CodexComputerUseTool tool, TestUiWindow window, AgentExecutionContext context,
        bool screenshot = false, bool text = false)
    {
        var reply = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "get_window_state",
            window = window.Target,
            include_screenshot = screenshot,
            include_text = text
        }), context, CancellationToken.None);
        Assert.False(reply.IsError, reply.Text);
        return Json(reply);
    }

    private static int IndexOf(JsonElement observation, string role, string name)
    {
        var tree = observation.GetProperty("accessibility").GetProperty("tree").GetString()!;
        var match = Regex.Match(tree, $@"\[(\d+)\] {role} ""{Regex.Escape(name)}""");
        Assert.True(match.Success, tree);
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Descriptor_fits_server_manifest_limits_and_schema_accepts_batches()
    {
        using var tool = Tool();
        Assert.True(tool.Descriptor.Description.Length <= 8000);
        Assert.True(tool.Descriptor.InputSchema.GetRawText().Length <= 65536);
        var schema = SchemaGuard.Compile(tool.Descriptor.InputSchema);
        Assert.True(SchemaGuard.Matches(schema, WireJson.Element(new
        {
            action = "batch",
            window = new { app = "notepad" },
            observation_id = "obs_0123456789abcdef0123456789abcdef",
            actions = new object[]
            {
                new { action = "click", target = new { role = "button", name = "Save" } },
                new { action = "type_text", text = "hello", method = "paste" },
                new { action = "wait_for", condition = new { type = "window", title_contains = "Save As" }, timeout_ms = 3000 },
                new { action = "press_key", keys = new[] { "ctrl+a", "delete" } }
            },
            return_state = "screenshot"
        })));
        Assert.False(SchemaGuard.Matches(schema, WireJson.Element(new
        {
            action = "batch",
            actions = new object[] { new { action = "get_window_state" } }
        })));
        Assert.False(SchemaGuard.Matches(schema, WireJson.Element(new
        {
            action = "batch",
            actions = new object[] { new { action = "click", unknown = 1 } }
        })));
    }

    [Fact]
    public async Task Observation_returns_compact_tree_and_jpeg_without_inline_base64()
    {
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        var reply = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "get_window_state",
            window = window.Target,
            include_text = true
        }), Context(), CancellationToken.None);

        Assert.False(reply.IsError, reply.Text);
        Assert.DoesNotContain("base64", reply.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("data:image", reply.Text, StringComparison.Ordinal);
        var image = Assert.Single(reply.Images!);
        Assert.Equal("image/jpeg", image.MimeType);
        var body = Json(reply);
        Assert.StartsWith("obs_", body.GetProperty("observation_id").GetString());
        var tree = body.GetProperty("accessibility").GetProperty("tree").GetString()!;
        Assert.Contains("Button \"Apply\"", tree);
        Assert.Contains("id=Input", tree);
        Assert.DoesNotContain("Text \"Apply\"", tree);
    }

    [Fact]
    public async Task Batch_drives_live_selectors_and_consumes_the_observation()
    {
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        var context = Context();
        var observation = await Observe(tool, window, context);
        var observationId = observation.GetProperty("observation_id").GetString();

        var reply = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            window = window.Target,
            observation_id = observationId,
            actions = new object[]
            {
                new { action = "set_value", target = new { automation_id = "Input" }, value = "hello" },
                new { action = "perform_secondary_action", target = new { role = "button", name = "Apply" }, secondary_action = "invoke" },
                new { action = "wait_for", condition = new { type = "element", target = new { name = "applied:hello" } }, timeout_ms = 3000 }
            },
            return_state = "accessibility"
        }), context, CancellationToken.None);

        Assert.False(reply.IsError, reply.Text);
        var body = Json(reply);
        Assert.Equal("completed", body.GetProperty("status").GetString());
        Assert.Equal(3, body.GetProperty("completed").GetInt32());
        Assert.Equal("applied:hello", window.ReadText("Result"));
        Assert.StartsWith("obs_", body.GetProperty("state").GetProperty("observation_id").GetString());
        Assert.True(body.TryGetProperty("effect", out _));

        var replay = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "set_value",
            window = window.Target,
            observation_id = observationId,
            target = new { automation_id = "Input" },
            value = "again"
        }), context, CancellationToken.None);
        Assert.True(replay.IsError);
        Assert.Contains("STALE_OBSERVATION", replay.Text);
        Assert.Equal("hello", window.ReadText("Input"));
    }

    [Fact]
    public async Task Element_index_and_find_target_the_observed_elements()
    {
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        var context = Context();
        var observation = await Observe(tool, window, context, text: true);
        var checkbox = IndexOf(observation, "CheckBox", "Enable feature");
        var toggled = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "perform_secondary_action",
            window = window.Target,
            observation_id = observation.GetProperty("observation_id").GetString(),
            element_index = checkbox,
            secondary_action = "toggle"
        }), context, CancellationToken.None);
        Assert.False(toggled.IsError, toggled.Text);
        Assert.Equal("checked", window.ReadText("Enable"));

        var found = await tool.ExecuteAsync(WireJson.Element(new { action = "find", window = window.Target, query = "Item 3" }), context,
            CancellationToken.None);
        Assert.False(found.IsError, found.Text);
        var matches = Json(found);
        Assert.Contains("ListItem \"Item 3\"", matches.GetProperty("matches").GetString());
        var selected = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "perform_secondary_action",
            window = window.Target,
            observation_id = matches.GetProperty("observation_id").GetString(),
            element_index = 0,
            secondary_action = "select"
        }), context, CancellationToken.None);
        Assert.False(selected.IsError, selected.Text);
        Assert.Equal("Item 3", window.ReadText("Items"));
    }

    [Fact]
    public async Task Wait_for_reports_met_conditions_and_timeouts()
    {
        using var window = TestUiWindow.Start();
        using var tool = Tool();
        var met = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "wait_for",
            window = window.Target,
            condition = new { type = "element", target = new { role = "button", name = "Apply" } },
            timeout_ms = 2000
        }), Context(), CancellationToken.None);
        Assert.False(met.IsError, met.Text);
        Assert.True(Json(met).GetProperty("met").GetBoolean());

        var timedOut = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "wait_for",
            window = window.Target,
            condition = new { type = "element", target = new { name = "No such control" } },
            timeout_ms = 300
        }), Context(), CancellationToken.None);
        Assert.True(timedOut.IsError);
        Assert.False(Json(timedOut).GetProperty("met").GetBoolean());
    }

    [Theory]
    [InlineData(false, "idle", "cancelled_by_user")]
    [InlineData(true, "sent:", "completed")]
    public async Task Irreversible_actions_wait_for_the_review_countdown(bool approve, string expected, string status)
    {
        using var window = TestUiWindow.Start();
        var overlay = new FakeOverlay { ReviewResult = approve };
        using var tool = Tool(overlay);
        var context = Context();
        var observation = await Observe(tool, window, context);
        var reply = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            window = window.Target,
            observation_id = observation.GetProperty("observation_id").GetString(),
            actions = new object[] { new { action = "perform_secondary_action", target = new { name = "Send message" }, secondary_action = "invoke" } }
        }), context, CancellationToken.None);

        Assert.Equal(status, Json(reply).GetProperty("status").GetString());
        Assert.Contains(overlay.Reviews, message => message.Contains("Send message", StringComparison.Ordinal));
        Assert.Equal(expected, window.ReadText("Result"));
    }

    [Fact]
    public async Task Physical_user_input_interrupts_before_the_next_step()
    {
        using var window = TestUiWindow.Start();
        using var tool = Tool(monitor: new FakeMonitor(UserInterrupt.UserActive));
        var context = Context();
        var observation = await Observe(tool, window, context);
        var reply = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            window = window.Target,
            observation_id = observation.GetProperty("observation_id").GetString(),
            actions = new object[] { new { action = "set_value", target = new { automation_id = "Input" }, value = "blocked" } }
        }), context, CancellationToken.None);

        var body = Json(reply);
        Assert.True(reply.IsError);
        Assert.Equal("interrupted_by_user", body.GetProperty("status").GetString());
        Assert.Equal(0, body.GetProperty("completed").GetInt32());
        Assert.Equal("", window.ReadText("Input"));
    }

    [Fact]
    public async Task Escape_twice_stops_the_run_and_requests_pause()
    {
        using var window = TestUiWindow.Start();
        using var tool = Tool(monitor: new FakeMonitor(UserInterrupt.EmergencyStop));
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        tool.EmergencyStopRequested += reason => stopped.TrySetResult(reason);
        var context = Context();
        var observation = await Observe(tool, window, context);
        var reply = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "set_value",
            window = window.Target,
            observation_id = observation.GetProperty("observation_id").GetString(),
            target = new { automation_id = "Input" },
            value = "blocked"
        }), context, CancellationToken.None);

        Assert.True(reply.IsError);
        Assert.Equal("stopped", Json(reply).GetProperty("status").GetString());
        Assert.Contains("Esc", await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("", window.ReadText("Input"));
    }

    [Fact]
    public async Task Ungranted_application_is_refused_before_observation_or_input()
    {
        using var window = TestUiWindow.Start();
        var request = new StubTool(fail: true);
        using var tool = Tool(requestAccess: request);
        var reply = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "get_window_state",
            window = window.Target
        }), Context(full: false), CancellationToken.None);

        Assert.True(reply.IsError);
        Assert.Equal(1, request.Calls);
        Assert.Null(reply.Images);
    }

    [Fact]
    public async Task Annotations_map_elements_and_zoom_returns_a_detail_image()
    {
        using var window = TestUiWindow.Start();
        var overlay = new FakeOverlay();
        using var tool = Tool(overlay);
        var context = Context();
        var observation = await Observe(tool, window, context, screenshot: true, text: true);
        var apply = IndexOf(observation, "Button", "Apply");
        var annotated = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "annotate",
            window = window.Target,
            observation_id = observation.GetProperty("observation_id").GetString(),
            shapes = new object[] { new { type = "circle", element_index = apply, text = "Click here" } }
        }), context, CancellationToken.None);
        Assert.False(annotated.IsError, annotated.Text);
        var circle = Assert.Single(overlay.Shapes);
        var bounds = observation.GetProperty("window").GetProperty("bounds").EnumerateArray().Select(value => value.GetInt32()).ToArray();
        Assert.True(circle.Box.IntersectsWith(new Rectangle(bounds[0], bounds[1], bounds[2], bounds[3])));

        var zoom = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "zoom",
            window = window.Target,
            observation_id = observation.GetProperty("observation_id").GetString(),
            screenshot_id = observation.GetProperty("screenshot_id").GetString(),
            region = new[] { 0, 0, 200, 120 }
        }), context, CancellationToken.None);
        Assert.False(zoom.IsError, zoom.Text);
        Assert.Single(zoom.Images!);
    }

    [Fact]
    public async Task Display_coordinates_work_while_ungranted_windows_are_masked()
    {
        // Without grants every application window is greyed out in display screenshots. The drift check before a
        // coordinate step must compare that masked observation with an equally masked live frame, or a large ungranted
        // window alone would make every coordinate step fail as STALE_OBSERVATION.
        var area = System.Windows.SystemParameters.WorkArea;
        using var window = TestUiWindow.Start(width: (int)area.Width - 80, height: (int)area.Height - 80);
        var overlay = new FakeOverlay();
        using var tool = Tool(overlay);
        var context = Context(full: false);
        var displays = Json(await tool.ExecuteAsync(WireJson.Element(new { action = "list_displays" }), context, CancellationToken.None));
        var primary = displays.GetProperty("displays").EnumerateArray()
            .First(display => display.TryGetProperty("primary", out var flag) && flag.ValueKind == JsonValueKind.True)
            .GetProperty("number").GetInt32();
        var observed = Json(await tool.ExecuteAsync(WireJson.Element(new { action = "get_screen_state", display = primary }),
            context, CancellationToken.None));
        var reply = await tool.ExecuteAsync(WireJson.Element(new
        {
            action = "batch",
            display = primary,
            observation_id = observed.GetProperty("observation_id").GetString(),
            screenshot_id = observed.GetProperty("screenshot_id").GetString(),
            actions = new object[] { new { action = "annotate", shapes = new object[] { new { type = "point", coordinate = new[] { 20, 20 } } } } }
        }), context, CancellationToken.None);
        Assert.False(reply.IsError, reply.Text);
        Assert.Contains(overlay.Shapes, shape => shape.Kind == "point");
    }

    [Fact]
    public void Key_chords_parse_named_extended_and_function_keys()
    {
        Assert.Null(KeyChord.Parse("ctrl+shift+t", out var keys));
        Assert.Equal([0x11, 0x10, 0x54], keys.Select(key => (int)key.Vk));
        Assert.Null(KeyChord.Parse("alt+F4", out keys));
        Assert.Equal([0x12, 0x73], keys.Select(key => (int)key.Vk));
        Assert.Null(KeyChord.Parse("PageDown", out keys));
        Assert.True(Assert.Single(keys).Extended);
        Assert.Null(KeyChord.Parse("KP_Enter", out keys));
        Assert.Equal((0x0D, true), (Assert.Single(keys).Vk, keys[0].Extended));
        Assert.Null(KeyChord.Parse("ctrl+plus", out keys));
        Assert.Equal([0x11, 0xBB], keys.Select(key => (int)key.Vk));
        Assert.NotNull(KeyChord.Parse("ctrl+hyperspace", out _));
        Assert.NotNull(KeyChord.Parse("", out _));
    }

    [Theory]
    [InlineData(0, 1920)]
    [InlineData(-1280, 3200)]
    [InlineData(0, 3840)]
    public void Absolute_input_coordinates_land_on_every_pixel(int left, int width)
    {
        var desk = new Rectangle(left, 0, width, 1080);
        for (var x = left; x < left + width; x++)
        {
            var (normalized, _) = DesktopInput.Normalize(new Point(x, 0), desk);
            Assert.Equal(x, left + (int)((long)normalized * width / 65536));
        }
    }

    [Theory]
    [InlineData("Send", true)]
    [InlineData("Gửi tin nhắn", true)]
    [InlineData("Xoá vĩnh viễn", true)]
    [InlineData("Place order", true)]
    [InlineData("Format", false)]
    [InlineData("Sort order", false)]
    [InlineData("Settings", false)]
    public void Irreversible_labels_are_classified(string label, bool sensitive)
    {
        Assert.Equal(sensitive, SensitiveActions.ForElement(label, null) is not null);
        Assert.NotNull(SensitiveActions.ForElement(null, "SendButton"));
        Assert.NotNull(SensitiveActions.ForChord("shift+delete"));
        Assert.Null(SensitiveActions.ForChord("ctrl+c"));
    }

    [Fact]
    public void Signatures_report_changed_regions_in_image_pixels()
    {
        using var before = new Bitmap(640, 480);
        using (var graphics = Graphics.FromImage(before)) graphics.Clear(Color.White);
        using var after = (Bitmap)before.Clone();
        using (var graphics = Graphics.FromImage(after)) graphics.FillRectangle(Brushes.Black, 320, 240, 100, 60);
        var (ratio, cells, region) = FrameCapture.Compare(FrameCapture.Signature(before), FrameCapture.Signature(after), new Size(640, 480));
        Assert.InRange(ratio, 0.01, 0.1);
        Assert.True(cells > 3);
        Assert.True(region!.Value.Contains(new Point(360, 260)));
        Assert.Equal(0, FrameCapture.Compare(FrameCapture.Signature(before), FrameCapture.Signature(before), new Size(640, 480)).Cells);
    }

    [Fact]
    public void Observation_maps_downscaled_screenshot_pixels_to_the_screen()
    {
        var store = new ComputerUseObservationStore<string>();
        var observation = store.Capture("s", (nint)7, new Rectangle(100, 50, 2000, 1000), [], true,
            frame: new Rectangle(100, 50, 2000, 1000), scale: 0.5);
        Assert.Equal(new Size(1000, 500), observation.ImageSize);
        Assert.Equal(new Point(300, 250), observation.ToScreen(new Point(100, 100)));
        Assert.Equal(new Rectangle(50, 25, 100, 50), observation.ToImage(new Rectangle(200, 100, 200, 100)));
    }

    [Fact]
    public void Plans_request_the_grants_their_steps_need()
    {
        static CodexComputerUseTool.StepPlan Plan(object step) => CodexComputerUseTool.Plan(WireJson.Element(step), 0);
        Assert.Equal(InputNeed.Click, Plan(new { action = "click", coordinate = new[] { 1, 2 } }).Need);
        Assert.Equal(InputNeed.FullMouse, Plan(new { action = "click", coordinate = new[] { 1, 2 }, modifiers = new[] { "ctrl" } }).Need);
        Assert.Equal(InputNeed.FullMouse, Plan(new { action = "right_click", target = new { name = "x" } }).Need);
        Assert.Equal(InputNeed.Keyboard, Plan(new { action = "type_text", text = "x" }).Need);
        Assert.Equal(CodexComputerUseTool.AccessFlags.SystemKeys, Plan(new { action = "press_key", key = "tab", modifiers = new[] { "alt" } }).Flags);
        Assert.Equal(CodexComputerUseTool.AccessFlags.ClipboardWrite, Plan(new { action = "type_text", text = "x", method = "paste" }).Flags);
        Assert.True(Plan(new { action = "drag", path = new[] { new[] { 1, 2 }, new[] { 3, 4 } } }).UsesCoordinates);
        Assert.Throws<ArgumentException>(() => Plan(new { action = "press_key", key = "ctrl+hyperspace" }));

        // A right or middle double-click is as powerful as a right click (a console pastes the clipboard on right-click).
        Assert.Equal(InputNeed.Click, Plan(new { action = "double_click", coordinate = new[] { 1, 2 } }).Need);
        Assert.Equal(InputNeed.FullMouse, Plan(new { action = "double_click", coordinate = new[] { 1, 2 }, button = "right" }).Need);
        Assert.Equal(InputNeed.FullMouse, Plan(new { action = "double_click", coordinate = new[] { 1, 2 }, button = "middle" }).Need);
        // Key aliases cannot sidestep the system-shortcut grant, and every Windows-key chord (Start, Run, clipboard history) needs it.
        foreach (var chord in new[] { "lwin+l", "rwin+d", "superl+r", "lalt+f4", "altgr+f4", "lalt+tab", "win", "win+v" })
            Assert.True(Plan(new { action = "press_key", key = chord }).Flags == CodexComputerUseTool.AccessFlags.SystemKeys, chord);
        Assert.Equal(CodexComputerUseTool.AccessFlags.None, Plan(new { action = "press_key", key = "lctrl+c" }).Flags);
    }

    [Theory]
    [InlineData("lshift+delete", "shift+delete", true)]
    [InlineData("control+return", "ctrl+enter", true)]
    [InlineData("shift+controll+kp_enter", "ctrl+shift+enter", true)]
    [InlineData("metal+l", "meta+l", false)]
    [InlineData("ralt+F4", "alt+f4", false)]
    public void Chord_aliases_reach_the_same_review_and_grant_checks(string alias, string canonical, bool review)
    {
        Assert.Null(KeyChord.Parse(alias, out var keys));
        Assert.Equal(canonical, KeyChord.Canonical(keys));
        Assert.Equal(review, SensitiveActions.ForChord(KeyChord.Canonical(keys)) is not null);
    }

    [Fact]
    public void Colors_accept_names_and_hex()
    {
        Assert.Equal(Color.FromArgb(255, 0xEF, 0x44, 0x44).ToArgb(), CodexComputerUseTool.ParseColor("red", "#000").ToArgb());
        Assert.Equal(Color.FromArgb(255, 0x11, 0x22, 0x33).ToArgb(), CodexComputerUseTool.ParseColor("#123", "#000").ToArgb());
        Assert.Equal(Color.FromArgb(0x80, 0x10, 0x20, 0x30).ToArgb(), CodexComputerUseTool.ParseColor("#80102030", "#000").ToArgb());
        Assert.Throws<ArgumentException>(() => CodexComputerUseTool.ParseColor("not-a-color", "#000"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
