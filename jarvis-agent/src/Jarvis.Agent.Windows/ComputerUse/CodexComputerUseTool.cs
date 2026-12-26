using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using Jarvis.Agent.Core;
using Jarvis.Agent.Windows.ComputerUse;
using Jarvis.Protocol;
using JarvisCode.App.Services;

namespace Jarvis.Agent.Windows;

/// <summary>
/// Unified Windows computer-use surface. Observations bind every input to the exact window/display state that
/// justified it; batches, live selectors, wait conditions and effect summaries keep the model-to-desktop loop short,
/// while app grants, Arm/Pause, approvals and the user's own mouse/keyboard always take precedence.
/// </summary>
public sealed partial class CodexComputerUseTool : IAgentTool, IDisposable
{
    internal const int MaxSteps = 50;
    /// <summary>One run drives the desktop at a time, across sessions; interleaved input from two runs would corrupt both.</summary>
    private static readonly SemaphoreSlim InputLock = new(1, 1);
    private readonly UiSettingsStore _settings;
    private readonly IAgentTool _requestAccess;
    private readonly IAgentTool _openApplication;
    private readonly IComputerUseOverlay _overlay;
    private readonly IUserInputMonitor _monitor;
    private readonly int _reviewMs;
    private readonly bool _requireTakeoverMonitor;
    private readonly ComputerUseObservationStore<UiaNode> _observations = new();
    private readonly FrameLedger _frames = new();
    private readonly ZoomLedger _zooms = new();
    private readonly RepeatLedger _repeats = new();
    private readonly AppNotes _notes;

    /// <summary>Raised when the user presses Esc twice while Jarvis is driving the desktop.</summary>
    public event Action<string>? EmergencyStopRequested;

    public CodexComputerUseTool(UiSettingsStore settings, IAgentTool requestAccess, IAgentTool openApplication)
        : this(settings, requestAccess, openApplication, new LayeredComputerUseOverlay(handle => IsDeniedWindow(settings, handle)), new UserInputMonitor(),
            requireTakeoverMonitor: true) { }

    private static bool IsDeniedWindow(UiSettingsStore settings, nint handle)
    {
        try { return ComputerUseAppPolicy.IsDenied(settings.Current, DesktopWindows.AppFor(handle)); }
        catch (ArgumentException) { return false; }
    }

    /// <param name="requireTakeoverMonitor">
    /// Refuse pointer and keyboard input when the low-level hooks that notice the user taking over (and Esc twice) are not
    /// running. Tests that inject a monitor without hooks pass false.
    /// </param>
    internal CodexComputerUseTool(UiSettingsStore settings, IAgentTool requestAccess, IAgentTool openApplication,
        IComputerUseOverlay overlay, IUserInputMonitor monitor, int reviewMs = 2000, bool requireTakeoverMonitor = false)
    {
        _settings = settings;
        _requestAccess = requestAccess;
        _openApplication = openApplication;
        _overlay = overlay;
        _monitor = monitor;
        _reviewMs = reviewMs;
        _requireTakeoverMonitor = requireTakeoverMonitor;
        _notes = new AppNotes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings.FilePath)) ?? ".", "computer-use-app-notes.json"));
        _monitor.EmergencyStop += OnEmergencyStop;
        DesktopWindows.EnsureProcessDpiAwareness();
        Descriptor = new ToolDescriptor("computer_use.computer_use", "computer_use", "computer", Description, Schema(),
            ReadOnly: false, Sensitive: true);
    }

    public ToolDescriptor Descriptor { get; }

    public async Task<ToolReply> ExecuteAsync(JsonElement arguments, AgentExecutionContext context, CancellationToken ct)
    {
        using var consent = ToolConsentScope.Enter(context.FullPermission, ct);
        try
        {
            var action = Str(arguments, "action") ?? throw new ArgumentException("action is required.");
            return action switch
            {
                "list_windows" => Reply(new { windows = DesktopWindows.Enumerate().Where(window => !CaptureMask.IsSecretWindow(window.Handle, window.App)).Select(WindowJson).ToArray() }),
                "get_window" => Reply(WindowJson(DesktopWindows.Describe(ResolveTarget(arguments).Handle))),
                "list_apps" => Reply(new { apps = ListApps() }),
                "list_displays" => Reply(new { displays = Displays().Select(DisplayJson).ToArray() }),
                "launch_app" => await LaunchAppAsync(arguments, context, ct).ConfigureAwait(false),
                "get_window_state" => await GetWindowStateAsync(arguments, context, ct).ConfigureAwait(false),
                "get_screen_state" => await GetScreenStateAsync(arguments, context, ct).ConfigureAwait(false),
                "find" => await FindAsync(arguments, context, ct).ConfigureAwait(false),
                "zoom" => await ZoomAsync(arguments, context, ct).ConfigureAwait(false),
                "watch" => await WatchAsync(arguments, context, ct).ConfigureAwait(false),
                "wait_for" => await WaitForStandaloneAsync(arguments, context, ct).ConfigureAwait(false),
                "wait" => await WaitStandaloneAsync(arguments, ct).ConfigureAwait(false),
                "annotate" => await AnnotateStandaloneAsync(arguments, context, ct).ConfigureAwait(false),
                "clear_annotations" => ClearAnnotations(context),
                "app_notes" => AppNotesAction(arguments),
                "batch" => await RunAsync(arguments, StepsOf(arguments), context, batch: true, ct).ConfigureAwait(false),
                _ when StepActions.Contains(action) => await RunAsync(arguments, [arguments], context, batch: false, ct).ConfigureAwait(false),
                _ => ToolReply.Error("Unknown computer_use action.")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException
            or COMException or ElementNotAvailableException or ExternalException)
        {
            return ToolReply.Error(ex.Message);
        }
    }

    /// <summary>Clears this session's on-screen annotations.</summary>
    public void ClearAnnotations(string? scope) => _overlay.Clear(scope);

    public void Dispose()
    {
        _monitor.EmergencyStop -= OnEmergencyStop;
        (_monitor as IDisposable)?.Dispose();
        _overlay.Dispose();
    }

    private void OnEmergencyStop()
    {
        _overlay.Clear(null);
        EmergencyStopRequested?.Invoke("The user pressed Esc twice while Jarvis was controlling the desktop.");
    }

    private ToolReply ClearAnnotations(AgentExecutionContext context)
    {
        _overlay.Clear(context.IsolationScopeId);
        return Reply(new { cleared = true });
    }

    // ---- targets ----

    internal sealed record Target(string Kind, nint Key, nint Handle, string App, uint Pid, int Display, Rectangle Frame)
    {
        public bool IsWindow => Kind == "window";
    }

    private static nint DisplayKey(int display) => -display;

    private Target ResolveTarget(JsonElement args)
    {
        if (args.TryGetProperty("display", out var displayNode) && displayNode.ValueKind == JsonValueKind.Number)
        {
            var number = displayNode.GetInt32();
            var display = Displays().FirstOrDefault(item => item.Number == number)
                ?? throw new ArgumentException($"Display {number} does not exist. Call list_displays.");
            return new Target("display", DisplayKey(number), 0, "", 0, number, display.Bounds);
        }
        var handle = ResolveWindowHandle(args);
        var window = DesktopWindows.Describe(handle);
        if (CaptureMask.IsSecretWindow(handle, window.App)) throw new ArgumentException(SecretRefusal(window.App));
        return new Target("window", handle, handle, window.App, window.ProcessId, 0, window.Bounds);
    }

    private static string SecretRefusal(string app) =>
        $"{app} is a password manager or credential window. Jarvis never reads or operates it; ask the user to do this step themselves.";

    private static nint ResolveWindowHandle(JsonElement args)
    {
        string? app = null, title = null;
        long? id = null;
        if (args.TryGetProperty("window", out var windowNode) && windowNode.ValueKind == JsonValueKind.Object)
        {
            if (windowNode.TryGetProperty("id", out var idNode) && idNode.ValueKind == JsonValueKind.Number) id = idNode.GetInt64();
            app = Str(windowNode, "app");
            title = Str(windowNode, "title");
        }
        else if (args.TryGetProperty("id", out var idNode) && idNode.ValueKind == JsonValueKind.Number) id = idNode.GetInt64();
        if (id is { } explicitId)
        {
            var handle = (nint)explicitId;
            if (!DesktopWindows.IsValid(handle)) throw new ArgumentException("Window handle is no longer valid. Call list_windows again.");
            if (!string.IsNullOrWhiteSpace(app) && !DesktopWindows.MatchesApp(DesktopWindows.AppFor(handle), app))
                throw new ArgumentException("Window handle does not belong to the requested application.");
            return handle;
        }
        if (string.IsNullOrWhiteSpace(app) && string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("window (id, or app/title to pick the frontmost match), id, or display is required for this action.");
        var match = DesktopWindows.Enumerate().FirstOrDefault(window =>
            (string.IsNullOrWhiteSpace(app) || DesktopWindows.MatchesApp(window.App, app)) &&
            (string.IsNullOrWhiteSpace(title) || window.Title.Contains(title, StringComparison.OrdinalIgnoreCase)));
        return match?.Handle ?? throw new ArgumentException(
            $"No visible window matches app '{app}' title '{title}'. Call list_windows or launch_app.");
    }

    private static IReadOnlyList<DisplayInfo> Displays()
    {
        using var dpi = DpiScope.Enter();
        return ComputerUseService.Displays();
    }

    private static object DisplayJson(DisplayInfo display) => new
    {
        number = display.Number,
        name = display.Name,
        bounds = new[] { display.Bounds.Left, display.Bounds.Top, display.Bounds.Width, display.Bounds.Height },
        primary = display.IsPrimary ? true : (bool?)null
    };

    internal static object WindowJson(DesktopWindow window) => new
    {
        app = window.App,
        id = window.Handle.ToInt64(),
        title = window.Title,
        bounds = new[] { window.Bounds.Left, window.Bounds.Top, window.Bounds.Width, window.Bounds.Height },
        minimized = window.Minimized,
        maximized = window.Maximized ? true : (bool?)null,
        foreground = window.Foreground ? true : (bool?)null
    };

    // ---- access ----

    [Flags]
    internal enum AccessFlags { None = 0, ClipboardRead = 1, ClipboardWrite = 2, SystemKeys = 4 }

    private async Task<ToolReply?> EnsureAccessAsync(string app, InputNeed need, AccessFlags flags, AgentExecutionContext context,
        CancellationToken ct)
    {
        string? Refusal()
        {
            var settings = _settings.Current;
            if (CaptureMask.IsSecretApp(app)) return SecretRefusal(app);
            return ComputerUseGrants.RefusalFor(settings, context.SessionId, app, need)
                ?? ((flags & AccessFlags.ClipboardRead) != 0 ? ComputerUseGrants.ClipboardRefusal(settings, context.SessionId, true) : null)
                ?? ((flags & AccessFlags.ClipboardWrite) != 0 ? ComputerUseGrants.ClipboardRefusal(settings, context.SessionId, false) : null)
                ?? ((flags & AccessFlags.SystemKeys) != 0 ? SystemKeyRefusal(settings, context.SessionId) : null);
        }
        if (Refusal() is null) return null;
        if (CaptureMask.IsSecretApp(app)) return ToolReply.Error(SecretRefusal(app));
        if (ComputerUseAppPolicy.IsDenied(_settings.Current, app)) return ToolReply.Error(ComputerUseAppPolicy.Refusal(app));
        var request = await _requestAccess.ExecuteAsync(WireJson.Element(new
        {
            apps = new[] { app },
            reason = "Use computer_use to inspect and control " + app,
            clipboardRead = (flags & AccessFlags.ClipboardRead) != 0,
            clipboardWrite = (flags & AccessFlags.ClipboardWrite) != 0,
            systemKeyCombos = (flags & AccessFlags.SystemKeys) != 0
        }), context, ct).ConfigureAwait(false);
        if (request.IsError) return request;
        var refusal = Refusal();
        return refusal is null ? null : ToolReply.Error(refusal);
    }

    /// <summary>Mirrors the baseline systemKeyCombos grant (standing setting or this session's grant set).</summary>
    private static string? SystemKeyRefusal(UiSettings settings, string? sessionId)
    {
        if (!settings.RequireComputerUseGrants || settings.ComputerUseSystemKeyCombos) return null;
        if (settings.ComputerUseGrantsBySession.TryGetValue(string.IsNullOrEmpty(sessionId) ? "" : sessionId, out var set) && set.SystemKeyCombos)
            return null;
        return "This is a system-level shortcut. computer_use requests the `systemKeyCombos` grant; the user did not grant it.";
    }

    private bool ClipboardWriteAllowed(string? sessionId) =>
        ComputerUseGrants.ClipboardRefusal(_settings.Current, sessionId, read: false) is null;

    // ---- discovery ----

    private sealed record AppEntry(string Identifier, bool Running, int Windows);

    private static IReadOnlyList<AppEntry> ListApps()
    {
        var apps = DesktopWindows.Enumerate().GroupBy(window => window.App, StringComparer.OrdinalIgnoreCase)
            .Select(group => new AppEntry(group.Key, true, group.Count())).ToList();
        var names = new HashSet<string>(apps.Select(item => item.Identifier), StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var shortcut in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(shortcut);
                if (names.Add(name)) apps.Add(new AppEntry(name, false, 0));
                if (apps.Count >= 1000) return apps;
            }
        }
        return apps;
    }

    private async Task<ToolReply> LaunchAppAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
    {
        var app = RequiredString(args, "app_identifier");
        var access = await EnsureAccessAsync(app, InputNeed.Keyboard, AccessFlags.None, context, ct).ConfigureAwait(false);
        if (access is not null) return access;
        var before = DesktopWindows.Enumerate().Select(window => window.Handle).ToHashSet();
        var reply = await _openApplication.ExecuteAsync(WireJson.Element(new { app }), context, ct).ConfigureAwait(false);
        if (reply.IsError) return reply;
        var timeout = Int(args, "timeout_ms", 8000, 500, 30000);
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < timeout)
        {
            var windows = DesktopWindows.Enumerate();
            var fresh = windows.Where(window => !before.Contains(window.Handle)).Take(5).ToArray();
            var match = fresh.FirstOrDefault(window => DesktopWindows.MatchesApp(window.App, app))
                ?? windows.FirstOrDefault(window => DesktopWindows.MatchesApp(window.App, app))
                ?? fresh.FirstOrDefault();
            if (match is not null)
                return Reply(new { launched = app, window = WindowJson(match), new_windows = fresh.Select(WindowJson).ToArray(), elapsed_ms = timer.ElapsedMilliseconds });
            await Task.Delay(120, ct).ConfigureAwait(false);
        }
        return Reply(new { launched = app, window = (object?)null, message = reply.Text, elapsed_ms = timer.ElapsedMilliseconds,
            hint = "No window appeared yet. Call list_windows, or wait_for a window." });
    }

    // ---- argument helpers ----

    internal static string? Str(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.String ? node.GetString() : null;

    internal static bool Has(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var node) && node.ValueKind != JsonValueKind.Null;

    internal static int Int(JsonElement args, string name, int fallback, int min, int max)
    {
        if (!Has(args, name)) return fallback;
        var node = args.GetProperty(name);
        if (node.ValueKind != JsonValueKind.Number || !node.TryGetInt32(out var value)) throw new ArgumentException(name + " must be an integer.");
        if (value < min || value > max) throw new ArgumentException($"{name} must be {min}..{max}.");
        return value;
    }

    internal static bool Bool(JsonElement args, string name, bool fallback) =>
        Has(args, name) ? args.GetProperty(name).ValueKind == JsonValueKind.True : fallback;

    internal static string RequiredString(JsonElement args, string name, bool allowEmpty = false)
    {
        var text = Str(args, name) ?? throw new ArgumentException(name + " is required.");
        if (!allowEmpty && string.IsNullOrWhiteSpace(text)) throw new ArgumentException(name + " is required.");
        return text;
    }

    internal static Point ReadPoint(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Array) throw new ArgumentException(name + " must be [x,y].");
        var items = value.EnumerateArray().ToArray();
        if (items.Length != 2 || items.Any(item => item.ValueKind != JsonValueKind.Number))
            throw new ArgumentException(name + " must contain exactly two numbers.");
        return new((int)Math.Round(items[0].GetDouble()), (int)Math.Round(items[1].GetDouble()));
    }

    internal static Rectangle ReadBox(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Array) throw new ArgumentException(name + " must be [x,y,width,height].");
        var items = value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Number ? (int)Math.Round(item.GetDouble())
            : throw new ArgumentException(name + " must contain numbers.")).ToArray();
        if (items.Length != 4 || items[2] <= 0 || items[3] <= 0) throw new ArgumentException(name + " must be [x,y,width,height] with positive size.");
        return new Rectangle(items[0], items[1], items[2], items[3]);
    }

    internal static UiaSelector? ReadSelector(JsonElement args, string name)
    {
        if (!Has(args, name)) return null;
        var node = args.GetProperty(name);
        if (node.ValueKind != JsonValueKind.Object) throw new ArgumentException(name + " must be an object.");
        var selector = new UiaSelector(Str(node, "name"), Str(node, "name_contains"), Str(node, "role"), Str(node, "automation_id"),
            Str(node, "class_name"), Str(node, "value_contains"), Int(node, "index", 0, 0, 200),
            Str(node, "query") is { } query && !string.IsNullOrWhiteSpace(query) ? query.Trim() : null, Has(node, "index"));
        if (selector.IsEmpty) throw new ArgumentException(name + " needs query, name, name_contains, role, automation_id, class_name or value_contains.");
        return selector;
    }

    private static ToolReply Reply(object value) => new(JsonSerializer.Serialize(value, WireJson.Options));
}
