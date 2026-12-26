using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using Jarvis.Agent.Core;
using Jarvis.Agent.Windows.ComputerUse;
using Jarvis.Protocol;
using JarvisCode.App.Services;

namespace Jarvis.Agent.Windows;

public sealed partial class CodexComputerUseTool
{
    internal static readonly HashSet<string> StepActions = new(StringComparer.Ordinal)
    {
        "click", "double_click", "right_click", "move", "drag", "scroll", "press_key", "type_text", "set_value",
        "perform_secondary_action", "activate_window", "window_action", "wait", "wait_for", "clipboard_read",
        "clipboard_write", "annotate"
    };

    private static readonly HashSet<string> FatalCodes = new(StringComparer.Ordinal)
    {
        "USER_INTERRUPTED", "EMERGENCY_STOP", "FOREGROUND_DENIED", "FOREGROUND_LOST", "TARGET_OCCLUDED", "STALE_OBSERVATION",
        "STALE_ELEMENT", "CANCELLED_BY_USER", "ELEVATED_TARGET", "WINDOW_CLOSED", "APP_NOT_GRANTED", "TIME_BUDGET",
        "TYPE_NOT_DELIVERED", "INPUT_BLOCKED", "MODIFIER_HELD", "TAKEOVER_MONITOR_UNAVAILABLE", "TARGET_CHANGED", "REPEAT_NO_EFFECT"
    };

    private static readonly HashSet<string> Consequences = new(StringComparer.Ordinal)
    {
        "none", "send", "delete", "pay", "credentials", "run", "move", "agree"
    };

    /// <summary>Steps that neither send input nor change the UI: no input lock, and they never make two attempts different.</summary>
    private static readonly HashSet<string> PassiveSteps = new(StringComparer.Ordinal)
    {
        "wait", "wait_for", "clipboard_read", "clipboard_write", "annotate"
    };

    /// <summary>Steps that drive the physical pointer or keyboard; they need the takeover hooks.</summary>
    private static readonly HashSet<string> DeviceSteps = new(StringComparer.Ordinal)
    {
        "click", "double_click", "right_click", "move", "drag", "scroll", "press_key", "type_text"
    };

    private static readonly TimeSpan RunBudget = TimeSpan.FromSeconds(90);

    internal sealed record StepPlan(int Index, string Action, JsonElement Args, InputNeed Need, AccessFlags Flags, bool UsesCoordinates,
        IReadOnlyList<(string Text, IReadOnlyList<KeySpec> Keys)> Chords);

    private sealed class Run
    {
        public required Target Target { get; init; }
        public required ComputerUseObservation<UiaNode> Observation { get; init; }
        public required SpeedProfile Speed { get; init; }
        public required AgentExecutionContext Context { get; init; }
        public required UiSettings Settings { get; init; }
        public required CancellationToken Ct { get; init; }
        public required bool Visualize { get; init; }
        public required Stopwatch Timer { get; init; }
        public IUserInputScope Input { get; set; } = NullUserInputMonitor.Instance.Begin();
        public List<string> Notes { get; } = [];
        /// <summary>Where the last pointer action landed (screen pixels), for the marker on the returned screenshot.</summary>
        public Point? LastPointer { get; set; }
        /// <summary>"pixels" (screenshot pixels) or "norm1000" (0..1000 on both axes).</summary>
        public string Space { get; init; } = "pixels";
        /// <summary>When set, coordinates are pixels of this zoom image.</summary>
        public ZoomLedger.Crop? Zoom { get; init; }
        /// <summary>The observation's screenshot in gray, for checking the area under a coordinate before input.</summary>
        public GrayFrame? Baseline { get; set; }
        /// <summary>Capture mode that reproduces the observation's backend ("screen" or "window").</summary>
        public string? BaselineMode { get; set; }
        /// <summary>A capture of the screen as it is now; dropped after every step because steps change the screen.</summary>
        public GrayFrame? Current { get; set; }
    }

    private sealed record WaitOutcome(bool Met, long WaitedMs, string Detail);

    private static IReadOnlyList<JsonElement> StepsOf(JsonElement args)
    {
        if (!args.TryGetProperty("actions", out var node) || node.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("batch requires actions: [{action: ...}, ...].");
        var steps = node.EnumerateArray().ToArray();
        if (steps.Length is 0 or > MaxSteps) throw new ArgumentException($"batch accepts 1..{MaxSteps} actions.");
        return steps;
    }

    internal static StepPlan Plan(JsonElement step, int index)
    {
        if (step.ValueKind != JsonValueKind.Object) throw new ArgumentException($"actions[{index}] must be an object.");
        var action = Str(step, "action") ?? throw new ArgumentException($"actions[{index}].action is required.");
        if (!StepActions.Contains(action)) throw new ArgumentException($"actions[{index}]: '{action}' is not an input step.");
        if (Str(step, "consequence") is { } consequence && !Consequences.Contains(consequence))
            throw new ArgumentException($"actions[{index}].consequence must be one of {string.Join(", ", Consequences)}.");
        var flags = AccessFlags.None;
        var chords = new List<(string, IReadOnlyList<KeySpec>)>();
        var modified = ParseModifiers(step).Count > 0;
        var need = action switch
        {
            "click" or "double_click" => ParseButton(Str(step, "button")) == MouseButton.Left && !modified ? InputNeed.Click : InputNeed.FullMouse,
            "right_click" or "drag" => InputNeed.FullMouse,
            "scroll" or "window_action" => InputNeed.Click,
            "perform_secondary_action" => Str(step, "secondary_action") == "focus" ? InputNeed.Pointer : InputNeed.Click,
            "press_key" or "type_text" or "set_value" => InputNeed.Keyboard,
            _ => InputNeed.Pointer
        };
        if (action == "press_key")
        {
            foreach (var chord in ChordTexts(step))
            {
                if (KeyChord.Parse(chord, out var keys) is { } error) throw new ArgumentException($"actions[{index}]: {error}");
                chords.Add((chord, keys));
                // Every Windows-key chord is a shell shortcut (Start, Run, clipboard history, lock), whatever its spelling.
                if (ComputerUseGrants.IsSystemShortcut(chord) || ComputerUseGrants.IsSystemShortcut(KeyChord.Canonical(keys)) ||
                    keys.Any(key => key.Vk is 0x5B or 0x5C))
                    flags |= AccessFlags.SystemKeys;
            }
        }
        if (action == "type_text" && Str(step, "method") == "paste") flags |= AccessFlags.ClipboardWrite;
        if (action == "clipboard_read") flags |= AccessFlags.ClipboardRead;
        if (action == "clipboard_write") flags |= AccessFlags.ClipboardWrite;
        var coordinates = Has(step, "coordinate") || Has(step, "path") || Has(step, "to_coordinate") ||
            (action == "annotate" && step.TryGetProperty("shapes", out var shapes) && shapes.ValueKind == JsonValueKind.Array &&
             shapes.EnumerateArray().Any(shape => Has(shape, "coordinate") || Has(shape, "box") || Has(shape, "points") || Has(shape, "to")));
        return new StepPlan(index, action, step, need, flags, coordinates, chords);
    }

    private static IEnumerable<string> ChordTexts(JsonElement step)
    {
        if (step.TryGetProperty("keys", out var keys) && keys.ValueKind == JsonValueKind.Array)
        {
            var list = keys.EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
            if (list.Length is 0 or > 20) throw new ArgumentException("keys must contain 1..20 chords.");
            foreach (var item in list) yield return item;
            yield break;
        }
        var key = RequiredString(step, "key");
        var modifiers = step.TryGetProperty("modifiers", out var node) && node.ValueKind == JsonValueKind.Array
            ? node.EnumerateArray().Select(item => item.GetString() ?? "").Where(item => item.Length > 0).ToArray()
            : [];
        yield return string.Join('+', modifiers.Append(key));
    }

    private static IReadOnlyList<KeySpec> ParseModifiers(JsonElement step)
    {
        if (!step.TryGetProperty("modifiers", out var node) || node.ValueKind != JsonValueKind.Array) return [];
        var result = new List<KeySpec>();
        foreach (var item in node.EnumerateArray())
        {
            if (KeyChord.Parse(item.GetString() ?? "", out var keys) is { } error) throw new ArgumentException(error);
            result.AddRange(keys);
        }
        return result;
    }

    private static MouseButton ParseButton(string? value) => value switch
    {
        null or "left" => MouseButton.Left,
        "right" => MouseButton.Right,
        "middle" => MouseButton.Middle,
        _ => throw new ArgumentException("button must be left, right, or middle.")
    };

    // ---- execution ----

    private async Task<ToolReply> RunAsync(JsonElement args, IReadOnlyList<JsonElement> steps, AgentExecutionContext context, bool batch,
        CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        var plans = steps.Select(Plan).ToArray();
        var target = ResolveTarget(args);
        var flags = plans.Aggregate(AccessFlags.None, (all, plan) => all | plan.Flags);
        if (target.IsWindow)
        {
            var access = await EnsureAccessAsync(target.App, plans.Max(plan => plan.Need), flags, context, ct).ConfigureAwait(false);
            if (access is not null) return access;
        }
        else if (flags != AccessFlags.None)
        {
            var settings = _settings.Current;
            var refusal = ((flags & AccessFlags.ClipboardRead) != 0 ? ComputerUseGrants.ClipboardRefusal(settings, context.SessionId, true) : null)
                ?? ((flags & AccessFlags.ClipboardWrite) != 0 ? ComputerUseGrants.ClipboardRefusal(settings, context.SessionId, false) : null)
                ?? ((flags & AccessFlags.SystemKeys) != 0 ? SystemKeyRefusal(settings, context.SessionId) : null);
            if (refusal is not null) return ToolReply.Error(refusal + " Use a window target so computer_use can request the grant.");
        }
        var returnState = Str(args, "return_state") ?? "none";
        if (returnState != "none") _ = StateOptions(args, returnState);
        return await Task.Run(() => Execute(args, plans, target, context, batch, returnState, timer, ct), ct).ConfigureAwait(false);
    }

    private ToolReply Execute(JsonElement args, StepPlan[] plans, Target target, AgentExecutionContext context, bool batch, string returnState,
        Stopwatch timer, CancellationToken ct)
    {
        var acting = plans.Any(plan => !PassiveSteps.Contains(plan.Action));
        if (acting && !InputLock.Wait(TimeSpan.FromSeconds(5), ct))
            throw new AgentRequestException("DESKTOP_BUSY",
                "Another computer_use call is controlling the desktop right now, so nothing was sent. Wait a moment, observe again, then retry.");
        try { return ExecuteExclusive(args, plans, target, context, batch, returnState, timer, acting, ct); }
        finally { if (acting) InputLock.Release(); }
    }

    private ToolReply ExecuteExclusive(JsonElement args, StepPlan[] plans, Target target, AgentExecutionContext context, bool batch,
        string returnState, Stopwatch timer, bool acting, CancellationToken ct)
    {
        using var dpi = DpiScope.Enter();
        if (_requireTakeoverMonitor && plans.Any(plan => DeviceSteps.Contains(plan.Action)))
        {
            using var probe = _monitor.Begin();
            if (!probe.HooksActive)
                throw new AgentRequestException("TAKEOVER_MONITOR_UNAVAILABLE",
                    "Jarvis could not start its mouse/keyboard watch, so it could not notice the user taking over or pressing Esc twice. " +
                    "No input was sent. Restart the Jarvis Agent and try again.");
        }
        var coordinates = plans.Any(plan => plan.UsesCoordinates);
        var observation = PeekAction(args, context, target, coordinates);
        var wantEffect = Bool(args, "effect", true);
        var settleMs = Int(args, "settle_ms", returnState == "none" ? 1000 : 1500, 0, 5000);
        var run = new Run
        {
            Target = target,
            Observation = observation,
            Speed = SpeedProfile.Parse(Str(args, "speed")),
            Context = context,
            Settings = _settings.Current,
            Ct = ct,
            Visualize = Bool(args, "visualize", false),
            Timer = timer,
            Space = ReadSpace(args),
            Zoom = ReadZoom(args, context, observation)
        };
        var attempt = acting ? AttemptOf(plans, run) : null;
        if (attempt is not null && _repeats.NoEffectRepeats(context.IsolationScopeId, target.Key, attempt) >= 2)
            throw new AgentRequestException("REPEAT_NO_EFFECT",
                "This exact input already ran twice in a row on this target without any visible effect, so it was not sent again " +
                "(the observation is still valid). Look at the screen and change approach: another element or selector, a keyboard route, " +
                "scroll the target into view, or wait_for what you expect.");
        // Consume before dispatch: once input begins the outcome is uncertain even if a later step fails.
        _observations.Consume(observation);

        // Pixels are only ever compared with a capture made the same way as the screenshot; a screen copy and a
        // PrintWindow rendering of an unchanged window still differ.
        var mode = CaptureModeFor(observation, target);
        Visual? before = null;
        if (wantEffect || coordinates) before = TrySample(target, run.Settings, context.SessionId, mode ?? "auto");
        var comparable = mode is not null && before is not null && before.Backend == observation.Backend;
        if (coordinates && comparable && observation.Signature is { } shot)
        {
            var drift = FrameCapture.Compare(shot, before!.Signature, observation.ImageSize);
            if (drift.Ratio > 0.3)
                throw new AgentRequestException("STALE_OBSERVATION",
                    $"The screen changed since the screenshot ({drift.Ratio:P0} of the frame). Observe again before using coordinates.");
        }
        if (coordinates && comparable && _frames.Get(observation.ScreenshotId, context.IsolationScopeId, target.Key) is { } shotFrame &&
            shotFrame.Gray.Comparable(before!.Gray))
        {
            run.Baseline = shotFrame.Gray;
            run.BaselineMode = mode;
            run.Current = before.Gray;
        }
        var windowsBefore = DesktopWindows.Enumerate().Select(window => window.Handle).ToHashSet();
        var titleBefore = target.IsWindow ? DesktopWindows.Title(target.Handle) : null;

        var results = new List<object>();
        object? firstResult = null;
        var completed = 0;
        var failures = 0;
        string? status = null;
        object? error = null;
        string? errorCode = null;
        using (var input = _monitor.Begin())
        {
            run.Input = input;
            ShowStatus(run);
            try
            {
                for (var i = 0; i < plans.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Interrupted(input, ct) is { } interrupt)
                    {
                        (status, error) = interrupt;
                        break;
                    }
                    if (timer.Elapsed > RunBudget)
                    {
                        status = "failed";
                        errorCode = "TIME_BUDGET";
                        error = new { step = i, code = errorCode, message = "The call reached its 90 s budget; the remaining steps were not run." };
                        break;
                    }
                    var plan = plans[i];
                    var stepTimer = Stopwatch.StartNew();
                    try
                    {
                        var result = ExecuteStep(plan, run);
                        completed++;
                        firstResult ??= result;
                        results.Add(new { i, action = plan.Action, ok = true, ms = stepTimer.ElapsedMilliseconds, result });
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ElementNotAvailableException
                        or System.Runtime.InteropServices.ExternalException or IOException or UnauthorizedAccessException)
                    {
                        failures++;
                        var code = (ex as AgentRequestException)?.Code ?? (ex is ElementNotAvailableException ? "STALE_ELEMENT" : "STEP_FAILED");
                        var message = ex is AgentRequestException && ex.Message.StartsWith(code + ": ", StringComparison.Ordinal)
                            ? ex.Message[(code.Length + 2)..] : ex.Message;
                        results.Add(new { i, action = plan.Action, ok = false, ms = stepTimer.ElapsedMilliseconds, code, error = message });
                        error = new { step = i, code, message };
                        errorCode = code;
                        // Esc twice outranks everything; a cancelled review keeps its "do not retry" outcome.
                        if (Interrupted(input, ct) is { } takeover && (takeover.Status == "stopped" || code != "CANCELLED_BY_USER"))
                        {
                            (status, error) = takeover;
                            errorCode = null;
                            break;
                        }
                        if (code == "CANCELLED_BY_USER") { status = "cancelled_by_user"; break; }
                        if (Bool(args, "stop_on_error", true) || FatalCodes.Contains(code)) { status = "failed"; break; }
                    }
                    finally { run.Current = null; }
                    var delay = Int(plan.Args, "delay_ms", 0, 0, 10000) + (i + 1 < plans.Length ? run.Speed.StepDelayMs : 0);
                    if (delay > 0 && ct.WaitHandle.WaitOne(delay)) ct.ThrowIfCancellationRequested();
                    if (i + 1 < plans.Length && i % 8 == 7) ShowStatus(run);
                }
                // Esc twice during the final step still has to stop Jarvis.
                if (status is null && input.Check() == UserInterrupt.EmergencyStop && Interrupted(input, ct) is { } late)
                    (status, error) = late;
            }
            // Held keys and buttons are process-wide; only a run that holds the input lock may release them.
            finally { if (acting) DesktopInput.ReleaseAll(); }
        }
        status ??= failures == 0 ? "completed" : completed == 0 ? "failed" : "partial";

        EffectOutcome? effect = null;
        if (wantEffect && results.Count > 0)
        {
            try { effect = Effect(run, before, windowsBefore, titleBefore, settleMs, ReactionMs(plans)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            {
                effect = new EffectOutcome(new { unavailable = ex.Message }, null);
            }
        }
        if (attempt is not null)
            _repeats.Record(context.IsolationScopeId, target.Key, attempt, status == "completed" ? effect?.Changed : null);
        // The model planned on pixels that are gone; show it the screen as it is now instead of making it ask.
        if (errorCode == "TARGET_CHANGED" && returnState == "none")
        {
            returnState = "screenshot";
            run.Notes.Add("The screenshot in this reply is current: plan the remaining steps from it.");
        }
        Observed? state = null;
        // Once the user has taken over, restoring or re-activating the target for a fresh observation would fight them.
        var userTookOver = status is "interrupted_by_user" or "stopped" or "cancelled_by_user" || ct.IsCancellationRequested;
        if (returnState != "none" && userTookOver)
            run.Notes.Add("No state was captured because the user took over; observe again once they are done.");
        else if (returnState != "none" && (!target.IsWindow || DesktopWindows.IsValid(target.Handle)))
        {
            try { state = Observe(target, context, StateOptions(args, returnState) with { Marker = run.LastPointer }); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            {
                run.Notes.Add("state unavailable: " + ex.Message);
            }
        }
        var images = state?.Image is null ? null : new[] { state.Image };
        var effectBody = effect?.Body;
        if (!batch)
        {
            if (status != "completed")
                return new ToolReply(JsonSerializer.Serialize(new { status, error, effect = effectBody, state = state?.Body, notes = Notes(run), elapsed_ms = timer.ElapsedMilliseconds },
                    WireJson.Options), true, images);
            return new ToolReply(JsonSerializer.Serialize(new
            {
                action_result = firstResult,
                effect = effectBody,
                state = state?.Body,
                notes = Notes(run),
                elapsed_ms = timer.ElapsedMilliseconds
            }, WireJson.Options), Images: images);
        }
        return new ToolReply(JsonSerializer.Serialize(new
        {
            status,
            completed,
            total = plans.Length,
            results,
            error,
            effect = effectBody,
            state = state?.Body,
            notes = Notes(run),
            elapsed_ms = timer.ElapsedMilliseconds
        }, WireJson.Options), status != "completed", images);
    }

    private static string[]? Notes(Run run) => run.Notes.Count == 0 ? null : [.. run.Notes];

    /// <summary>A small pill on the target's display so the user always knows Jarvis is acting and how to stop it.</summary>
    private void ShowStatus(Run run)
    {
        if (!_overlay.Available) return;
        var frame = run.Target.IsWindow ? run.Observation.Frame : run.Target.Frame;
        var display = Displays().FirstOrDefault(item => item.Bounds.IntersectsWith(frame))?.Bounds ?? frame;
        var anchor = new Point(display.Left + display.Width / 2 - 170, display.Top + 6);
        _overlay.Show("~status", [new OverlayShape("text", Rectangle.Empty, [anchor], "Jarvis is using this PC  ·  Esc Esc to stop",
            Color.FromArgb(230, 139, 92, 246), 2) { FontSize = 13, Background = Color.FromArgb(215, 24, 24, 38) }], 6000, replace: true);
    }

    private (string Status, object Error)? Interrupted(IUserInputScope input, CancellationToken ct)
    {
        switch (input.Settle(ct))
        {
            case UserInterrupt.EmergencyStop:
                return ("stopped", new
                {
                    code = "EMERGENCY_STOP",
                    message = "The user pressed Esc twice. Jarvis paused local control; stop and wait for the user to re-arm it."
                });
            case UserInterrupt.UserActive:
                return ("interrupted_by_user", new
                {
                    code = "USER_INTERRUPTED",
                    message = "The user moved the mouse or typed, so Jarvis yielded. Let the user finish, then observe again before continuing."
                });
            default:
                return null;
        }
    }

    /// <summary>Validates the observation an input call is bound to without consuming it yet (refusals leave it usable).</summary>
    private ComputerUseObservation<UiaNode> PeekAction(JsonElement args, AgentExecutionContext context, Target target, bool requireScreenshot)
    {
        var observationId = RequiredString(args, "observation_id");
        if (target.IsWindow && !DesktopWindows.IsValid(target.Handle))
            throw new AgentRequestException("WINDOW_CLOSED", "The window no longer exists. Call list_windows.");
        return _observations.RequireCurrent(context.IsolationScopeId, target.Key, observationId, CurrentBounds(target),
            Str(args, "screenshot_id"), requireScreenshot);
    }

    private static string ReadSpace(JsonElement args) => Str(args, "coordinate_space") switch
    {
        null or "pixels" => "pixels",
        "norm1000" => "norm1000",
        _ => throw new ArgumentException("coordinate_space must be pixels or norm1000.")
    };

    private ZoomLedger.Crop? ReadZoom(JsonElement args, AgentExecutionContext context, ComputerUseObservation<UiaNode> observation)
    {
        if (Str(args, "zoom_id") is not { } id) return null;
        var crop = _zooms.Get(id, context.IsolationScopeId) ?? throw new ArgumentException("zoom_id is unknown or expired. Zoom again.");
        if (crop.ObservationId != observation.ObservationId)
            throw new ArgumentException("zoom_id belongs to another observation. Zoom again on the current observation.");
        return crop;
    }

    /// <summary>The capture mode that reproduces the observation's backend, or null when no comparable capture is possible now.</summary>
    private static string? CaptureModeFor(ComputerUseObservation<UiaNode> observation, Target target) => observation.Backend switch
    {
        "print_window" => "window",
        // A screen copy of a window that something now covers would show the cover, not a change in the window.
        "screen" => !target.IsWindow || !DesktopWindows.IsOccluded(target.Handle, DesktopWindows.VisibleBounds(target.Handle)) ? "screen" : null,
        _ => null
    };

    /// <summary>How long to wait for a first visible reaction before reporting that nothing changed (opensky's settle limits).</summary>
    private static int ReactionMs(StepPlan[] plans) =>
        plans.Any(plan => plan.Action is "click" or "double_click" or "right_click" or "drag" or "perform_secondary_action") ? 900
        : plans.Any(plan => plan.Action is "press_key" or "type_text" or "set_value" or "scroll" or "window_action" or "activate_window") ? 600
        : 250;

    /// <summary>What an input call does, independent of observation ids: element identities, screen points, keys and text hashes.</summary>
    private static RepeatLedger.Attempt AttemptOf(StepPlan[] plans, Run run)
    {
        var key = new System.Text.StringBuilder();
        var points = new List<Point>();
        void Element(JsonElement args, string name)
        {
            if (!Has(args, name) || !args.GetProperty(name).TryGetInt32(out var index) || index < 0 || index >= run.Observation.Elements.Count) return;
            var node = run.Observation.Elements[index];
            key.Append(name).Append('=').Append(node.Role).Append('/').Append(node.Name).Append('/').Append(node.AutomationId).Append('|');
        }
        void Coordinate(JsonElement value)
        {
            try { points.Add(CoordinateToScreen(ReadPoint(value, "coordinate"), run, checkBounds: false)); }
            catch (ArgumentException) { key.Append("bad-point|"); }
        }
        foreach (var plan in plans)
        {
            if (PassiveSteps.Contains(plan.Action)) continue;
            var args = plan.Args;
            key.Append(plan.Action).Append(':');
            Element(args, "element_index");
            Element(args, "to_element_index");
            foreach (var name in new[] { "target", "to_target" })
                if (Has(args, name)) key.Append(name).Append('=').Append(args.GetProperty(name).GetRawText()).Append('|');
            foreach (var name in new[] { "coordinate", "to_coordinate" })
                if (Has(args, name)) Coordinate(args.GetProperty(name));
            if (Has(args, "path") && args.GetProperty("path").ValueKind == JsonValueKind.Array)
                foreach (var point in args.GetProperty("path").EnumerateArray()) Coordinate(point);
            foreach (var name in new[] { "button", "click_count", "modifiers", "key", "keys", "repeat", "scroll_direction", "scroll_amount",
                         "delta_x", "delta_y", "secondary_action", "window_action", "bounds", "method" })
                if (Has(args, name)) key.Append(name).Append('=').Append(args.GetProperty(name).GetRawText()).Append('|');
            // Text is remembered only as a length and a per-process hash.
            foreach (var name in new[] { "text", "value" })
                if (Str(args, name) is { } text) key.Append(name).Append('#').Append(text.Length).Append(':').Append(text.GetHashCode()).Append('|');
            key.Append(';');
        }
        return new RepeatLedger.Attempt(key.ToString(), [.. points]);
    }

    private object ExecuteStep(StepPlan plan, Run run) => plan.Action switch
    {
        "click" or "double_click" or "right_click" => Click(plan, run),
        "move" => Move(plan, run),
        "drag" => Drag(plan, run),
        "scroll" => Scroll(plan, run),
        "press_key" => PressKey(plan, run),
        "type_text" => TypeText(plan, run),
        "set_value" => SetValue(plan, run),
        "perform_secondary_action" => Secondary(plan, run),
        "activate_window" => ActivateStep(run),
        "window_action" => WindowAction(plan, run),
        "wait" => Wait(plan, run),
        "wait_for" => WaitForStep(plan, run),
        "clipboard_read" => ClipboardRead(),
        "clipboard_write" => ClipboardWrite(plan),
        "annotate" => Annotate(plan.Args, run.Target, run.Observation, run.Context),
        _ => throw new ArgumentException("Unsupported step " + plan.Action)
    };

    // ---- pointer steps ----

    private object Click(StepPlan plan, Run run)
    {
        var step = plan.Args;
        var button = plan.Action == "right_click" ? MouseButton.Right : ParseButton(Str(step, "button"));
        var count = plan.Action == "double_click" ? 2 : Int(step, "click_count", 1, 1, 3);
        var modifiers = ParseModifiers(step);
        var (point, node) = ResolvePoint(step, run, "", required: true);
        PrepareForPointer(run, point, plan.Need, "click");
        var label = node ?? UiaSnapshot.At(point);
        ReviewIfSensitive(run, label, button == MouseButton.Right ? "right-click" : count == 2 ? "double-click" : "click", point, plan);
        if (run.Visualize) _overlay.Flash(point, Caption(plan.Action, label));
        DesktopInput.Click(point, button, count, modifiers, run.Speed, run.Ct);
        run.LastPointer = point;
        return new { at = ImagePoint(run, point), element = Describe(label) };
    }

    private object Move(StepPlan plan, Run run)
    {
        var (point, node) = ResolvePoint(plan.Args, run, "", required: true);
        PrepareForPointer(run, point, InputNeed.Pointer, "move");
        if (run.Visualize) _overlay.Flash(point, null);
        DesktopInput.MoveTo(point, run.Speed, run.Ct);
        run.LastPointer = point;
        return new { at = ImagePoint(run, point), element = Describe(node) };
    }

    private object Drag(StepPlan plan, Run run)
    {
        var step = plan.Args;
        List<Point> path;
        if (Has(step, "path"))
        {
            var points = step.GetProperty("path").EnumerateArray().Select(item => ReadPoint(item, "path")).ToArray();
            if (points.Length is < 2 or > 256) throw new ArgumentException("drag path must contain 2..256 points.");
            path = points.Select(point => CoordinateToScreen(point, run)).ToList();
            VerifyPatch(run, path[0]);
            VerifyPatch(run, path[^1]);
        }
        else
        {
            var (from, _) = ResolvePoint(step, run, "", required: true);
            var (to, _) = ResolvePoint(step, run, "to_", required: true);
            path = [from, to];
        }
        PrepareForPointer(run, path[0], InputNeed.FullMouse, "drag");
        VerifyPointTarget(run, path[^1], InputNeed.FullMouse);
        ReviewDeclared(run, plan, "drag", path[^1]);
        if (run.Visualize) _overlay.Show("~flash", [new OverlayShape("path", Rectangle.Empty, [.. path], null, Color.FromArgb(230, 56, 189, 248), 3)], 900, false);
        DesktopInput.Drag(path, ParseButton(Str(step, "button")), ParseModifiers(step), run.Speed, run.Ct);
        run.LastPointer = path[^1];
        return new { from = ImagePoint(run, path[0]), to = ImagePoint(run, path[^1]), points = path.Count };
    }

    private object Scroll(StepPlan plan, Run run)
    {
        var step = plan.Args;
        var (point, node) = ResolvePoint(step, run, "", required: false);
        int clicksX = 0, clicksY = 0;
        if (Str(step, "scroll_direction") is { } direction)
        {
            var amount = Int(step, "scroll_amount", 3, 1, 50);
            (clicksX, clicksY) = direction switch
            {
                "up" => (0, amount),
                "down" => (0, -amount),
                "left" => (-amount, 0),
                "right" => (amount, 0),
                _ => throw new ArgumentException("scroll_direction must be up, down, left, or right.")
            };
        }
        else
        {
            static int Notches(double delta) => delta == 0 ? 0 : Math.Sign(delta) * Math.Max(1, (int)Math.Round(Math.Abs(delta) / 120d));
            var dx = Has(step, "delta_x") ? step.GetProperty("delta_x").GetDouble() : 0;
            var dy = Has(step, "delta_y") ? step.GetProperty("delta_y").GetDouble() : 0;
            clicksX = Notches(dx);
            clicksY = -Notches(dy);
        }
        if (clicksX == 0 && clicksY == 0) throw new ArgumentException("scroll needs scroll_direction (+scroll_amount) or delta_x/delta_y.");
        PrepareForPointer(run, point, InputNeed.Click, "scroll");
        DesktopInput.Scroll(point, clicksX, clicksY, run.Speed, run.Ct);
        run.LastPointer = point;
        return new { at = ImagePoint(run, point), notches_x = clicksX, notches_y = -clicksY, element = Describe(node) };
    }

    // ---- keyboard steps ----

    private object PressKey(StepPlan plan, Run run)
    {
        var repeat = Int(plan.Args, "repeat", 1, 1, 100);
        var hold = Int(plan.Args, "hold_ms", 0, 0, 10000);
        PrepareForKeyboard(run);
        var app = SafeApp(CuNative.GetForegroundWindow());
        var reviewed = false;
        foreach (var (text, keys) in plan.Chords)
        {
            var canonical = KeyChord.Canonical(keys);
            if ((SensitiveActions.ForChord(canonical) ?? SensitiveActions.ForKeyInApp(canonical, app)) is { } reason)
            {
                Review(run, $"press {text}", reason, FocusAnchor(run));
                reviewed = true;
            }
        }
        if (!reviewed) ReviewDeclared(run, plan, "press " + string.Join(" ", plan.Chords.Select(chord => chord.Text)), FocusAnchor(run));
        if (run.Visualize) _overlay.Flash(FocusAnchor(run), string.Join(" ", plan.Chords.Select(chord => chord.Text)));
        for (var r = 0; r < repeat; r++)
        {
            foreach (var (_, keys) in plan.Chords)
            {
                KeyboardGuard(run);
                DesktopInput.PressChord(keys, hold, run.Ct, () => KeyboardGuard(run));
                Thread.Sleep(Math.Max(10, run.Speed.TypeDelayMs));
            }
        }
        return new { pressed = plan.Chords.Select(chord => chord.Text).ToArray(), repeat = repeat > 1 ? repeat : (int?)null };
    }

    /// <summary>Paced typing (~64 characters a second) beyond this would outlast the call budget; paste or split instead.</summary>
    private const int MaxPacedChars = 3000;

    private object TypeText(StepPlan plan, Run run)
    {
        var step = plan.Args;
        var text = RequiredString(step, "text", allowEmpty: true);
        if (text.Length > 65536) throw new ArgumentException("text exceeds 65536 characters.");
        var method = Str(step, "method") ?? "auto";
        if (method is not ("auto" or "keys" or "paste")) throw new ArgumentException("method must be auto, keys, or paste.");
        UiaNode? node = null;
        if (Has(step, "element_index") || Has(step, "target"))
        {
            (_, node) = ResolvePoint(step, run, "", required: true);
            Focus(node!, run);
        }
        PrepareForKeyboard(run);
        var foreground = CuNative.GetForegroundWindow();
        var focusWindow = DesktopWindows.FocusedChild(foreground);
        var focusClass = focusWindow == 0 ? null : DesktopWindows.ClassName(focusWindow);
        var focused = UiaSnapshot.Focused();
        var app = SafeApp(foreground);
        var lineBreaks = text.AsSpan().IndexOfAny('\n', '\r') >= 0;
        var web = DesktopInput.WebField(focusClass);
        var reviewed = false;
        if (focused is { Password: true }) { Review(run, "type into a password field", "it enters credentials", FocusAnchor(run)); reviewed = true; }
        if (lineBreaks && SensitiveActions.IsTerminal(app))
        {
            Review(run, $"type {text.Count(c => c == '\n') + 1} lines into {app}", "each line break runs a command", FocusAnchor(run));
            reviewed = true;
        }
        else if (lineBreaks && !web && SensitiveActions.IsMessenger(app))
        {
            Review(run, $"type text with line breaks into {app}", "Enter may send the message", FocusAnchor(run));
            reviewed = true;
        }
        if (!reviewed) ReviewDeclared(run, plan, "type text", FocusAnchor(run));
        if (run.Visualize) _overlay.Flash(FocusAnchor(run), "type");
        var check = TypingCheck.Before(focused, text, focusWindow);
        var pasted = false;
        if (method == "paste" || (method == "auto" && ClipboardWriteAllowed(run.Context.SessionId) && (text.Length >= 200 || lineBreaks && web)))
        {
            pasted = DesktopInput.TryPaste(text, run.Ct, () => KeyboardGuard(run));
            if (!pasted && method == "paste") run.Notes.Add("The clipboard held non-text or privacy-marked data, so the text was typed instead of pasted.");
        }
        var paced = !pasted && !DesktopInput.BurstSafe(focusClass);
        if (!pasted && paced && run.Speed.TypeDelayMs == 0 && text.Length > MaxPacedChars)
            throw new ArgumentException($"This app needs typing at a safe pace (~{DesktopInput.PacedGapMs} ms per character), so {text.Length} characters " +
                $"would take too long. Use type_text steps of at most {MaxPacedChars} characters, or request_access with clipboardWrite so long text is pasted.");
        if (!pasted)
        {
            var progress = 0;
            try
            {
                DesktopInput.TypeText(text, run.Speed, run.Ct, typed => { progress = typed; KeyboardGuard(run); }, paced, softNewlines: web);
            }
            catch (AgentRequestException ex)
            {
                var detail = ex.Message.StartsWith(ex.Code + ": ", StringComparison.Ordinal) ? ex.Message[(ex.Code.Length + 2)..] : ex.Message;
                throw new AgentRequestException(ex.Code, $"{detail} {progress} of {text.Length} characters had been typed; inspect the field before typing the rest.");
            }
        }
        var verified = check is null ? null : TypingCheck.Verify(check, text, run.Ct);
        if (verified == "changed")
            run.Notes.Add("type_text: the field's text differs from what was typed (autocomplete, autocorrect, an input mask, a length limit, or lost keys). Check it before relying on it.");
        return new
        {
            typed = text.Length,
            method = pasted ? "paste" : paced ? "keys_paced" : "keys",
            into = Describe(node ?? (focused is { Password: true } ? null : focused)),
            password_field = focused is { Password: true } ? true : (bool?)null,
            verified,
            newlines = lineBreaks && web && !pasted ? "shift+enter" : null
        };
    }

    /// <summary>
    /// Re-checked before every chord and every typed batch: a long sequence must stop the moment focus leaves the
    /// target (a dialog of another app, the Start menu) or the user starts using the keyboard or mouse.
    /// </summary>
    private static void KeyboardGuard(Run run)
    {
        run.Ct.ThrowIfCancellationRequested();
        if (run.Input.Check() != UserInterrupt.None)
            throw new AgentRequestException("USER_INTERRUPTED", "The user took over the keyboard or mouse, so Jarvis stopped sending keys.");
        if (run.Timer.Elapsed > RunBudget)
            throw new AgentRequestException("TIME_BUDGET", "The call reached its 90 s budget, so Jarvis stopped sending keys.");
        RefuseHeldModifier();
        if (run.Target.IsWindow)
        {
            if (!DesktopWindows.ForegroundBelongsTo(run.Target.Handle))
                throw new AgentRequestException("FOREGROUND_LOST", "Focus left the target window, so Jarvis stopped sending keys. Observe again.");
            return;
        }
        if (ComputerUseGrants.CheckForeground(run.Settings, run.Context.SessionId, InputNeed.Keyboard) is { } refusal)
            throw new AgentRequestException("APP_NOT_GRANTED", refusal);
        var foreground = CuNative.GetForegroundWindow();
        RefuseSecretWindow(foreground);
        if (foreground != 0 && DesktopWindows.IsHigherIntegrity(DesktopWindows.ProcessId(foreground)))
            throw new AgentRequestException("ELEVATED_TARGET", $"'{SafeApp(foreground)}' runs as administrator; Windows blocks Jarvis' input.");
    }

    /// <summary>Password managers and credential windows never receive Jarvis' input, whatever the grants or scope.</summary>
    private static void RefuseSecretWindow(nint handle)
    {
        if (handle == 0) return;
        string app;
        try { app = DesktopWindows.AppFor(handle); }
        catch (ArgumentException) { return; }
        if (CaptureMask.IsSecretWindow(handle, app)) throw new AgentRequestException("APP_NOT_GRANTED", SecretRefusal(app));
    }

    /// <summary>A modifier the user holds would turn Jarvis' clicks and keys into other shortcuts.</summary>
    private static void RefuseHeldModifier()
    {
        if (DesktopInput.UserHeldModifier() is { } held)
            throw new AgentRequestException("MODIFIER_HELD",
                $"The {held} key is held down on the keyboard, so Jarvis' input would become a different shortcut. Ask the user to release it, then observe again.");
    }

    private void Focus(UiaNode node, Run run)
    {
        try
        {
            node.Element.SetFocus();
            Thread.Sleep(30);
        }
        catch (Exception ex) when (UiaSnapshot.IsUiaFailure(ex))
        {
            var point = ClickablePoint(node);
            PrepareForPointer(run, point, InputNeed.Click, "focus");
            DesktopInput.Click(point, MouseButton.Left, 1, [], run.Speed, run.Ct);
        }
    }

    // ---- UI Automation steps (no pointer or keyboard input; some providers still bring their window forward) ----

    private object SetValue(StepPlan plan, Run run)
    {
        var (_, node) = ResolvePoint(plan.Args, run, "", required: true, elementOnly: true);
        var value = RequiredString(plan.Args, "value", allowEmpty: true);
        if (value.Length > 65536) throw new ArgumentException("value exceeds 65536 characters.");
        EnsureNotElevated(run);
        var element = node!.Element;
        var anchor = ClickablePointOrCenter(node);
        if (node.Password) Review(run, "fill a password field", "it enters credentials", anchor);
        else ReviewDeclared(run, plan, $"set \"{UiaSnapshot.Clip(node.Name, 40)}\"", anchor);
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern setter && !setter.Current.IsReadOnly)
            setter.SetValue(value);
        else if (element.TryGetCurrentPattern(RangeValuePattern.Pattern, out var rangePattern) && rangePattern is RangeValuePattern range &&
                 double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            range.SetValue(number);
        else
            throw new AgentRequestException("PATTERN_UNSUPPORTED", "The element does not accept set_value. Click it and use type_text instead.");
        return new
        {
            element_index = node.Index >= 0 ? node.Index : (int?)null,
            element = Describe(node),
            value = node.Password ? $"[{value.Length} characters]" : UiaSnapshot.Clip(value, 80)
        };
    }

    private object Secondary(StepPlan plan, Run run)
    {
        var (_, node) = ResolvePoint(plan.Args, run, "", required: true, elementOnly: true);
        var operation = RequiredString(plan.Args, "secondary_action").ToLowerInvariant();
        EnsureNotElevated(run);
        var element = node!.Element;
        if (operation != "invoke") ReviewDeclared(run, plan, $"{operation} \"{UiaSnapshot.Clip(node.Name, 40)}\"", ClickablePointOrCenter(node));
        bool Try<T>(AutomationPattern id, Action<T> action) where T : BasePattern
        {
            if (!element.TryGetCurrentPattern(id, out var value) || value is not T typed) return false;
            action(typed);
            return true;
        }
        var pending = false;
        var done = operation switch
        {
            "invoke" => Try<InvokePattern>(InvokePattern.Pattern, invoke =>
            {
                ReviewIfSensitive(run, node, "invoke", ClickablePointOrCenter(node), plan);
                pending = !InvokeWithTimeout(invoke, 3000);
            }),
            "expand" => Try<ExpandCollapsePattern>(ExpandCollapsePattern.Pattern, p => p.Expand()),
            "collapse" => Try<ExpandCollapsePattern>(ExpandCollapsePattern.Pattern, p => p.Collapse()),
            "toggle" => Try<TogglePattern>(TogglePattern.Pattern, p => p.Toggle()),
            "select" => Try<SelectionItemPattern>(SelectionItemPattern.Pattern, p => p.Select()),
            "add_to_selection" => Try<SelectionItemPattern>(SelectionItemPattern.Pattern, p => p.AddToSelection()),
            "remove_from_selection" => Try<SelectionItemPattern>(SelectionItemPattern.Pattern, p => p.RemoveFromSelection()),
            "scroll_into_view" => Try<ScrollItemPattern>(ScrollItemPattern.Pattern, p => p.ScrollIntoView()),
            "focus" => Do(element.SetFocus),
            _ => throw new ArgumentException("secondary_action must be invoke, expand, collapse, toggle, select, add_to_selection, remove_from_selection, scroll_into_view, or focus.")
        };
        if (!done)
            throw new AgentRequestException("PATTERN_UNSUPPORTED", $"The element does not support '{operation}'. Use click or keyboard input instead.");
        return new { secondary_action = operation, element = Describe(node), state = StateAfter(element, operation), pending = pending ? true : (bool?)null };

        static bool Do(Action action) { action(); return true; }
    }

    /// <summary>The element's state after a state-changing pattern call, read back so the model knows it took effect.</summary>
    private static string? StateAfter(AutomationElement element, string operation)
    {
        try
        {
            return operation switch
            {
                "toggle" => element.GetCurrentPropertyValue(TogglePattern.ToggleStateProperty, true) is ToggleState state ? state.ToString().ToLowerInvariant() : null,
                "select" or "add_to_selection" or "remove_from_selection" =>
                    element.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty, true) is bool selected ? selected ? "selected" : "not selected" : null,
                "expand" or "collapse" => element.GetCurrentPropertyValue(ExpandCollapsePattern.ExpandCollapseStateProperty, true) is ExpandCollapseState expand
                    ? expand.ToString().ToLowerInvariant() : null,
                _ => null
            };
        }
        catch (Exception ex) when (UiaSnapshot.IsUiaFailure(ex)) { return null; }
    }

    /// <summary>Invoke can block until a modal dialog closes; never let it hang the tool call.</summary>
    private static bool InvokeWithTimeout(InvokePattern invoke, int milliseconds)
    {
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try { invoke.Invoke(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        worker.Start();
        if (!worker.Join(milliseconds)) return false;
        if (failure is not null) throw failure;
        return true;
    }

    private object ActivateStep(Run run)
    {
        if (!run.Target.IsWindow) throw new ArgumentException("activate_window needs a window target.");
        if (!DesktopWindows.Activate(run.Target.Handle))
            throw new AgentRequestException("FOREGROUND_DENIED", "Windows did not bring the window to the front.");
        return new { activated = WindowJson(DesktopWindows.Describe(run.Target.Handle)) };
    }

    private static object WindowAction(StepPlan plan, Run run)
    {
        if (!run.Target.IsWindow) throw new ArgumentException("window_action needs a window target.");
        var handle = run.Target.Handle;
        var operation = RequiredString(plan.Args, "window_action");
        switch (operation)
        {
            case "minimize": CuNative.ShowWindow(handle, CuNative.SwMinimize); break;
            case "maximize": CuNative.ShowWindow(handle, CuNative.SwMaximize); break;
            case "restore": CuNative.ShowWindow(handle, CuNative.SwRestore); break;
            case "bring_to_front":
                if (!DesktopWindows.Activate(handle)) throw new AgentRequestException("FOREGROUND_DENIED", "Windows did not bring the window to the front.");
                break;
            case "close": CuNative.PostMessage(handle, CuNative.WmClose, 0, 0); break;
            case "move":
            case "resize":
                if (!Has(plan.Args, "bounds")) throw new ArgumentException("move/resize need bounds [x,y,width,height] in screen pixels.");
                var bounds = ReadBox(plan.Args.GetProperty("bounds"), "bounds");
                if (bounds.Width < 80 || bounds.Height < 60) throw new ArgumentException("bounds must be at least 80x60.");
                if (CuNative.IsZoomed(handle)) CuNative.ShowWindow(handle, CuNative.SwRestore);
                CuNative.SetWindowPos(handle, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, CuNative.SwpNoZOrder | CuNative.SwpNoActivate);
                break;
            default: throw new ArgumentException("window_action must be minimize, maximize, restore, bring_to_front, close, move, or resize.");
        }
        Thread.Sleep(operation == "close" ? 250 : 120);
        object window = DesktopWindows.IsValid(handle) ? WindowJson(DesktopWindows.Describe(handle)) : new { closed = true };
        return new { window_action = operation, window };
    }

    private static object Wait(StepPlan plan, Run run)
    {
        var ms = Int(plan.Args, "ms", 500, 0, 10000);
        if (run.Ct.WaitHandle.WaitOne(ms)) run.Ct.ThrowIfCancellationRequested();
        return new { waited_ms = ms };
    }

    private object WaitForStep(StepPlan plan, Run run)
    {
        var outcome = WaitFor(plan.Args, run.Target, run.Context, run.Ct);
        if (!outcome.Met) throw new AgentRequestException("WAIT_TIMEOUT", outcome.Detail);
        return new { met = true, waited_ms = outcome.WaitedMs, detail = outcome.Detail };
    }

    private static object ClipboardRead()
    {
        var text = DesktopInput.OnSta(() =>
        {
            // Password managers mark what they copy; it never leaves the machine through Jarvis.
            if (System.Windows.Clipboard.GetDataObject() is { } data && MarkedPrivate(data)) return null;
            return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText()
                : System.Windows.Clipboard.ContainsFileDropList() ? "[files] " + string.Join("; ", System.Windows.Clipboard.GetFileDropList().Cast<string>())
                : System.Windows.Clipboard.ContainsImage() ? "[the clipboard holds an image]" : "";
        });
        if (text is null)
            throw new AgentRequestException("CLIPBOARD_PRIVATE",
                "The clipboard holds content an app marked private (for example a password from a password manager), so Jarvis does not read it.");
        return new { text = text.Length > 20000 ? text[..20000] + "…" : text, length = text.Length };
    }

    /// <summary>
    /// ExcludeClipboardContentFromMonitorProcessing (any value), or CanIncludeInClipboardHistory set to 0. A value of 1
    /// explicitly allows history, so it is not private; an unreadable value is treated as private.
    /// </summary>
    private static bool MarkedPrivate(System.Windows.IDataObject data)
    {
        var formats = data.GetFormats(false);
        if (formats.Contains("ExcludeClipboardContentFromMonitorProcessing")) return true;
        if (!formats.Contains("CanIncludeInClipboardHistory")) return false;
        try
        {
            if (data.GetData("CanIncludeInClipboardHistory") is MemoryStream stream && stream.Length >= 4)
            {
                var value = new byte[4];
                stream.Position = 0;
                stream.ReadExactly(value);
                return BitConverter.ToUInt32(value) == 0;
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or IOException or InvalidOperationException) { }
        return true;
    }

    private static object ClipboardWrite(StepPlan plan)
    {
        var text = RequiredString(plan.Args, "text", allowEmpty: true);
        if (text.Length > 65536) throw new ArgumentException("text exceeds 65536 characters.");
        DesktopInput.OnSta(() => { System.Windows.Clipboard.SetText(text); return true; });
        return new { written = text.Length };
    }

    // ---- targeting ----

    private (Point Screen, UiaNode? Node) ResolvePoint(JsonElement step, Run run, string prefix, bool required, bool elementOnly = false)
    {
        if (Has(step, prefix + "element_index"))
        {
            var node = ElementFor(step.GetProperty(prefix + "element_index"), run.Observation);
            return (elementOnly ? Point.Empty : ClickablePoint(node), node);
        }
        if (ReadSelector(step, prefix + "target") is { } selector)
        {
            var node = ResolveSelector(selector, run.Target, strict: true);
            return (elementOnly ? Point.Empty : ClickablePoint(node), node);
        }
        if (elementOnly) throw new ArgumentException($"Provide {prefix}element_index or {prefix}target.");
        if (Has(step, prefix + "coordinate"))
        {
            var screen = CoordinateToScreen(ReadPoint(step.GetProperty(prefix + "coordinate"), prefix + "coordinate"), run);
            VerifyPatch(run, screen);
            return (screen, null);
        }
        if (!required)
        {
            var frame = run.Target.IsWindow ? DesktopWindows.VisibleBounds(run.Target.Handle) : run.Target.Frame;
            return (new Point(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2), null);
        }
        throw new ArgumentException($"Provide {prefix}element_index, {prefix}target, or {prefix}coordinate.");
    }

    /// <summary>
    /// Maps a coordinate in the call's space (screenshot pixels, the 0..1000 grid, or pixels of a zoom image) to a physical
    /// screen pixel, without rounding through screenshot pixels so zoomed coordinates keep their precision.
    /// </summary>
    private static Point CoordinateToScreen(Point given, Run run, bool checkBounds = true)
    {
        var observation = run.Observation;
        var screen = MapToScreen(given, run.Space, run.Zoom, observation.ImageSize, observation.Frame, observation.Scale);
        if (checkBounds && run.Target.IsWindow && DesktopWindows.VisibleBounds(run.Target.Handle) != observation.Bounds)
            throw new AgentRequestException("STALE_OBSERVATION", "The window moved or resized after the screenshot. Observe again.");
        return screen;
    }

    internal static Point MapToScreen(Point given, string space, ZoomLedger.Crop? zoom, Size imageSize, Rectangle frame, double scale)
    {
        var size = zoom?.Image ?? imageSize;
        var what = zoom is null ? "screenshot" : "zoom image";
        double x = given.X, y = given.Y;
        if (space == "norm1000")
        {
            if (x < 0 || y < 0 || x > 1000 || y > 1000) throw new ArgumentException($"coordinate [{given.X},{given.Y}] is outside the 0..1000 grid.");
            x = Math.Min(size.Width - 0.5, x * size.Width / 1000.0);
            y = Math.Min(size.Height - 0.5, y * size.Height / 1000.0);
        }
        else if (x < 0 || y < 0 || x >= size.Width || y >= size.Height)
            throw new ArgumentException($"coordinate [{given.X},{given.Y}] is outside the {size.Width}x{size.Height} {what}.");
        if (zoom is not null)
        {
            x = zoom.Region.X + x * zoom.Region.Width / zoom.Image.Width;
            y = zoom.Region.Y + y * zoom.Region.Height / zoom.Image.Height;
        }
        // Rounding (to even) at the far edge must not step onto the neighbouring pixel outside the frame.
        return new Point(Math.Min(frame.Right - 1, frame.Left + (int)Math.Round(x / scale)), Math.Min(frame.Bottom - 1, frame.Top + (int)Math.Round(y / scale)));
    }

    /// <summary>
    /// Refuses a coordinate step when the area under it no longer looks like the screenshot the model planned on (a dropdown,
    /// dialog, toast or re-layout now sits there). Only the element under the point is compared, so a neighbour's hover or
    /// pressed state does not count, and an area that keeps changing by itself (video, spinner) is not compared at all.
    /// </summary>
    private void VerifyPatch(Run run, Point screen)
    {
        if (run.Baseline is not { } baseline || run.BaselineMode is not { } mode) return;
        var element = UiaSnapshot.At(screen);
        var patch = GrayFrame.TargetPatch(screen, element?.Bounds, DesktopWindows.DpiScale(screen));
        // Something now covers the spot; activation will uncover it and the hit test before input decides.
        if (run.Target.IsWindow && mode == "screen" && DesktopWindows.IsOccluded(run.Target.Handle, patch)) return;
        var now = run.Current ?? TryGray(run, mode);
        if (now is null || !baseline.Comparable(now)) return;
        run.Current = now;
        var diff = GrayFrame.Diff(baseline, now, patch);
        if (!GrayFrame.Significant(diff)) return;
        if (run.Ct.WaitHandle.WaitOne(90)) run.Ct.ThrowIfCancellationRequested();
        var later = TryGray(run, mode);
        var where = Format(ImagePoint(run, screen));
        if (later is not null && later.Comparable(now) && GrayFrame.Significant(GrayFrame.Diff(now, later, patch)))
        {
            run.Notes.Add($"The area at {where} keeps changing by itself (animation or video), so it was not compared with the screenshot.");
            return;
        }
        throw new AgentRequestException("TARGET_CHANGED",
            $"The screen at {where} no longer matches the screenshot ({Math.Round(100.0 * diff.Changed / diff.Total)}% of the target area changed), " +
            "so this step was not sent. Find the target again in the current screenshot and decide again; steps before this one already ran, do not repeat them.");
    }

    private static string Format(int[] point) => $"[{point[0]},{point[1]}]";

    private GrayFrame? TryGray(Run run, string mode) => TrySample(run.Target, run.Settings, run.Context.SessionId, mode)?.Gray;

    private static UiaNode ElementFor(JsonElement indexNode, ComputerUseObservation<UiaNode> observation)
    {
        if (indexNode.ValueKind != JsonValueKind.Number || !indexNode.TryGetInt32(out var index)) throw new ArgumentException("element_index must be an integer.");
        if (observation.Elements.Count == 0)
            throw new ArgumentException("This observation has no elements. Observe with include_text:true (or use find), or use target selectors.");
        if (index < 0 || index >= observation.Elements.Count)
            throw new ArgumentException($"element_index {index} is outside this observation's {observation.Elements.Count} elements.");
        var node = observation.Elements[index];
        string liveName;
        string liveRole;
        try
        {
            var current = node.Element.Current;
            liveName = current.Name ?? "";
            liveRole = current.ControlType?.ProgrammaticName?.Replace("ControlType.", "", StringComparison.Ordinal) ?? "Unknown";
        }
        catch (Exception ex) when (UiaSnapshot.IsUiaFailure(ex))
        {
            throw new AgentRequestException("STALE_ELEMENT", $"Element {index} ({node.Role} \"{UiaSnapshot.Clip(node.Name, 40)}\") no longer exists. Observe again or use a target selector.");
        }
        // Lists that reuse their item elements (virtualized or index-based providers) can show another item under the
        // same element after scrolling or sorting; acting on it would hit the wrong row.
        if (liveRole != node.Role || (node.Name.Length > 0 && !string.Equals(liveName.Trim(), node.Name.Trim(), StringComparison.Ordinal)))
            throw new AgentRequestException("STALE_ELEMENT",
                $"Element {index} was {node.Role} \"{UiaSnapshot.Clip(node.Name, 40)}\" but now reads {liveRole} \"{UiaSnapshot.Clip(liveName, 40)}\" " +
                "(the UI changed, e.g. a list scrolled or re-rendered). Observe again or use a target selector.");
        return node;
    }

    private static List<nint> TargetRoots(Target target)
    {
        var roots = new List<nint> { target.Handle };
        roots.AddRange(DesktopWindows.RelatedPopups(target.Handle, DesktopWindows.VisibleBounds(target.Handle)));
        return roots;
    }

    /// <summary>
    /// Resolves a live selector. With <paramref name="strict"/> (input steps), a selector without index that matches several
    /// distinct visible elements is refused rather than guessed; open menus and dialogs are preferred because they are on top.
    /// </summary>
    private static UiaNode ResolveSelector(UiaSelector selector, Target target, bool strict = false)
    {
        if (!target.IsWindow) throw new ArgumentException("target selectors need a window target.");
        var roots = TargetRoots(target);
        var checkAmbiguity = strict && !selector.IndexGiven && (selector.Query is null || TargetQuery.Parse(selector.Query).Ordinal is null);
        var matches = UiaSnapshot.Find(roots, selector, checkAmbiguity ? 12 : selector.Index + 1, TimeSpan.FromSeconds(3), main: target.Handle);
        if (checkAmbiguity && Ambiguous(selector, matches) is { } candidates)
            throw new AgentRequestException("AMBIGUOUS_TARGET",
                $"{candidates.Count} visible elements match {selector}: " +
                string.Join("; ", candidates.Take(6).Select((node, i) => $"[{i}] {node.Role} \"{UiaSnapshot.Clip(node.Name, 40)}\" @{node.Bounds.X},{node.Bounds.Y}")) +
                ". Add index (0-based, in this order), name a more specific role/name/automation_id, or use element_index from an observation.");
        if (matches.Count > selector.Index) return checkAmbiguity ? Preferred(matches) : matches[selector.Index];
        var suggestions = UiaSnapshot.Suggestions(roots, selector);
        throw new AgentRequestException("ELEMENT_NOT_FOUND", $"No element matches {selector}." +
            (suggestions.Count > 0 ? " Closest: " + string.Join("; ", suggestions) : ""));
    }

    /// <summary>
    /// Matches an input step could mean: visible and enabled, open layers first, the label text or image inside a matching
    /// control folded into that control, and a single control preferred over plain labels with the same name.
    /// </summary>
    private static List<UiaNode> Candidates(IReadOnlyList<UiaNode> matches)
    {
        var visible = matches.Where(node => !node.Offscreen && !node.Bounds.IsEmpty && node.Enabled).ToList();
        if (visible.Any(node => node.Layer is not null)) visible = visible.Where(node => node.Layer is not null).ToList();
        var distinct = visible.DistinctBy(node => (node.Role, node.Name, node.Bounds)).ToList();
        distinct = distinct.Where(node => node.Interactive ||
            !distinct.Any(other => !ReferenceEquals(other, node) && other.Interactive && other.Bounds.Contains(node.Bounds))).ToList();
        var interactive = distinct.Where(node => node.Interactive).ToList();
        return interactive.Count == 1 ? interactive : distinct;
    }

    private static UiaNode Preferred(IReadOnlyList<UiaNode> matches) => Candidates(matches).FirstOrDefault() ?? matches[0];

    private static List<UiaNode>? Ambiguous(UiaSelector selector, IReadOnlyList<UiaNode> matches)
    {
        var top = Candidates(matches);
        if (top.Count < 2) return null;
        if (selector.Query is { } query)
        {
            var parsed = TargetQuery.Parse(query);
            if (Math.Round(TargetQuery.Score(parsed, top[0]), 3) > Math.Round(TargetQuery.Score(parsed, top[1]), 3)) return null;
        }
        return top;
    }

    private static Point ClickablePoint(UiaNode node)
    {
        try
        {
            if (node.Element.TryGetClickablePoint(out var point)) return new Point((int)Math.Round(point.X), (int)Math.Round(point.Y));
            var rect = node.Element.Current.BoundingRectangle;
            if (rect.IsEmpty || node.Element.Current.IsOffscreen)
                throw new AgentRequestException("ELEMENT_NOT_VISIBLE",
                    $"{node.Role} \"{UiaSnapshot.Clip(node.Name, 40)}\" is off screen. Use perform_secondary_action scroll_into_view or scroll first.");
            return new Point((int)Math.Round(rect.Left + rect.Width / 2), (int)Math.Round(rect.Top + rect.Height / 2));
        }
        catch (ElementNotAvailableException)
        {
            throw new AgentRequestException("STALE_ELEMENT", $"{node.Role} \"{UiaSnapshot.Clip(node.Name, 40)}\" no longer exists. Observe again.");
        }
    }

    private static Point ClickablePointOrCenter(UiaNode node)
    {
        try { return ClickablePoint(node); }
        catch (AgentRequestException) { return new Point(node.Bounds.Left + node.Bounds.Width / 2, node.Bounds.Top + node.Bounds.Height / 2); }
    }

    // ---- guards ----

    private void PrepareForPointer(Run run, Point point, InputNeed need, string verb)
    {
        RefuseHeldModifier();
        if (run.Target.IsWindow)
        {
            EnsureNotElevated(run);
            if (!DesktopWindows.Activate(run.Target.Handle))
                throw new AgentRequestException("FOREGROUND_DENIED", "Windows did not bring the target window to the front, so pointer input was not sent.");
        }
        VerifyPointTarget(run, point, need);
    }

    private void VerifyPointTarget(Run run, Point point, InputNeed need)
    {
        var root = DesktopWindows.RootAt(point);
        RefuseSecretWindow(root);
        if (run.Target.IsWindow)
        {
            if (root == 0 || DesktopWindows.ProcessId(root) != run.Target.Pid)
            {
                var other = root == 0 ? "nothing" : SafeApp(root);
                throw new AgentRequestException("TARGET_OCCLUDED",
                    $"The point is covered by '{other}', not {run.Target.App}. Observe again (the window may be obscured or the UI changed).");
            }
            return;
        }
        if (ComputerUseGrants.CheckClickTarget(run.Settings, run.Context.SessionId, point, need) is { } refusal)
            throw new AgentRequestException("APP_NOT_GRANTED", refusal);
        if (root != 0 && DesktopWindows.IsHigherIntegrity(DesktopWindows.ProcessId(root)))
            throw new AgentRequestException("ELEVATED_TARGET", $"'{SafeApp(root)}' runs as administrator; Windows blocks Jarvis' input. Ask the user to do this step.");
    }

    private void PrepareForKeyboard(Run run)
    {
        if (run.Target.IsWindow)
        {
            EnsureNotElevated(run);
            if (!DesktopWindows.Activate(run.Target.Handle))
                throw new AgentRequestException("FOREGROUND_DENIED", "Windows did not bring the target window to the front, so keys were not sent.");
            if (!DesktopWindows.ForegroundBelongsTo(run.Target.Handle))
                throw new AgentRequestException("FOREGROUND_LOST", "Another application took focus; no keys were sent. Observe again.");
            return;
        }
        if (ComputerUseGrants.CheckForeground(run.Settings, run.Context.SessionId, InputNeed.Keyboard) is { } refusal)
            throw new AgentRequestException("APP_NOT_GRANTED", refusal);
        var foreground = CuNative.GetForegroundWindow();
        RefuseSecretWindow(foreground);
        if (foreground != 0 && DesktopWindows.IsHigherIntegrity(DesktopWindows.ProcessId(foreground)))
            throw new AgentRequestException("ELEVATED_TARGET", $"'{SafeApp(foreground)}' runs as administrator; Windows blocks Jarvis' input.");
    }

    private static void EnsureNotElevated(Run run)
    {
        if (!run.Target.IsWindow) return;
        if (!DesktopWindows.IsValid(run.Target.Handle)) throw new AgentRequestException("WINDOW_CLOSED", "The target window closed.");
        if (DesktopWindows.IsHigherIntegrity(run.Target.Pid))
            throw new AgentRequestException("ELEVATED_TARGET", $"{run.Target.App} runs as administrator; Windows blocks Jarvis' input. Ask the user to do this step.");
    }

    private static string SafeApp(nint handle)
    {
        try { return DesktopWindows.AppFor(handle); }
        catch (ArgumentException) { return "another window"; }
    }

    private void ReviewIfSensitive(Run run, UiaNode? node, string verb, Point anchor, StepPlan? plan = null)
    {
        // Judge the control the click operates, not the label text a hit test returns inside it.
        if (node is not null) node = UiaSnapshot.ActingControl(node);
        var reason = node is null ? null : SensitiveActions.ForElement(node.Name, node.AutomationId, node.Role);
        if (reason is null && node is { Role: "Button" or "SplitButton" or "Hyperlink" or "MenuItem" or "Custom" or "Text" })
            reason = SensitiveActions.ForDialogButton(node.Name, DialogText(anchor));
        reason ??= Declared(plan);
        if (reason is null) return;
        var label = node is null ? "" : node.Name.Length > 0 ? node.Name : node.AutomationId ?? node.Role;
        var box = node is null || node.Bounds.IsEmpty ? new Rectangle(anchor.X - 20, anchor.Y - 12, 40, 24) : Rectangle.Inflate(node.Bounds, 4, 4);
        Review(run, label.Length > 0 ? $"{verb} \"{UiaSnapshot.Clip(label, 40)}\"" : verb, reason, box);
    }

    /// <summary>A step's declared consequence only ever adds a review; "none" or nothing adds none.</summary>
    private static string? Declared(StepPlan? plan) =>
        plan is not null && Str(plan.Args, "consequence") is { } consequence && consequence != "none"
            ? $"the step is declared to {consequence switch { "pay" => "spend money", "credentials" => "enter credentials", "agree" => "accept terms or grant access", "run" => "run a command", _ => consequence }}"
            : null;

    private bool ReviewDeclared(Run run, StepPlan plan, string what, Point anchor)
    {
        if (Declared(plan) is not { } reason) return false;
        Review(run, what, reason, anchor);
        return true;
    }

    /// <summary>The title and text of the dialog window under <paramref name="at"/> (owned or a classic #32770 box), or null.</summary>
    private static string? DialogText(Point at)
    {
        var root = DesktopWindows.RootAt(at);
        if (root == 0 || (CuNative.GetWindow(root, CuNative.GwOwner) == 0 && DesktopWindows.ClassName(root) != "#32770")) return null;
        try
        {
            var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeFilter = Automation.ControlViewCondition };
            request.Add(AutomationElement.NameProperty);
            using (request.Activate())
            {
                var dialog = AutomationElement.FromHandle(root);
                var parts = new List<string> { dialog.Cached.Name ?? "" };
                var texts = dialog.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
                foreach (AutomationElement text in texts)
                {
                    if (parts.Count > 40) break;
                    parts.Add(text.Cached.Name ?? "");
                }
                var joined = string.Join(" ", parts.Where(part => !string.IsNullOrWhiteSpace(part)).Distinct());
                return joined.Length > 400 ? joined[..400] : joined;
            }
        }
        catch (Exception ex) when (UiaSnapshot.IsUiaFailure(ex)) { return null; }
    }

    private void Review(Run run, string what, string reason, Point anchor) =>
        Review(run, what, reason, new Rectangle(anchor.X - 24, anchor.Y - 14, 48, 28));

    private void Review(Run run, string what, string reason, Rectangle anchor)
    {
        if (_reviewMs <= 0) return;
        if (!_overlay.Available)
        {
            run.Notes.Add($"No on-screen review was possible before: {what} ({reason}).");
            return;
        }
        var seconds = Math.Round(_reviewMs / 1000.0, 1);
        var message = $"Jarvis will {what} in {seconds.ToString(CultureInfo.InvariantCulture)} s.  Press Esc or move the mouse to cancel.";
        if (!_overlay.Review(message, anchor, _reviewMs, run.Input, run.Ct))
            throw new AgentRequestException("CANCELLED_BY_USER", $"The user cancelled '{what}' during the review countdown. Do not retry unless the user asks.");
        run.Notes.Add($"Reviewed on screen before: {what}.");
    }

    private Point FocusAnchor(Run run)
    {
        var focused = UiaSnapshot.Focused();
        if (focused is { Bounds.IsEmpty: false } node) return new Point(node.Bounds.Left + node.Bounds.Width / 2, node.Bounds.Top + node.Bounds.Height / 2);
        var frame = run.Observation.Frame;
        return new Point(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2);
    }

    private static string Caption(string action, UiaNode? node) =>
        node is null || node.Name.Length == 0 ? action : action + " · " + UiaSnapshot.Clip(node.Name, 32);

    /// <summary>A screen pixel in the call's coordinate space (screenshot pixels, zoom pixels, or the 0..1000 grid).</summary>
    private static int[] ImagePoint(Run run, Point screen)
    {
        var observation = run.Observation;
        var x = (screen.X - observation.Frame.Left) * observation.Scale;
        var y = (screen.Y - observation.Frame.Top) * observation.Scale;
        if (run.Zoom is { } zoom)
        {
            x = (x - zoom.Region.X) * zoom.Image.Width / zoom.Region.Width;
            y = (y - zoom.Region.Y) * zoom.Image.Height / zoom.Region.Height;
        }
        if (run.Space == "norm1000")
        {
            var size = run.Zoom?.Image ?? observation.ImageSize;
            x = x * 1000 / size.Width;
            y = y * 1000 / size.Height;
        }
        return [(int)Math.Round(x), (int)Math.Round(y)];
    }

    private static object? Describe(UiaNode? node) => node is null ? null : new
    {
        role = node.Role,
        name = node.Name.Length == 0 ? null : UiaSnapshot.Clip(node.Name, 80),
        automation_id = node.AutomationId
    };

    // ---- waiting and effects ----

    private WaitOutcome WaitFor(JsonElement args, Target target, AgentExecutionContext context, CancellationToken ct)
    {
        if (!args.TryGetProperty("condition", out var condition) || condition.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("wait_for needs condition {type: element|window|title|screen, ...}.");
        var type = RequiredString(condition, "type");
        var state = Str(condition, "state");
        var timeout = Int(args, "timeout_ms", 5000, 0, 30000);
        var timer = Stopwatch.StartNew();
        using var dpi = DpiScope.Enter();
        Func<(bool Met, string Detail)> check;
        switch (type)
        {
            case "element":
            {
                var selector = ReadSelector(condition, "target") ?? throw new ArgumentException("element conditions need target {name|role|...}.");
                if (!target.IsWindow) throw new ArgumentException("element conditions need a window target.");
                state ??= "appears";
                if (state is not ("appears" or "disappears" or "enabled" or "focused"))
                    throw new ArgumentException("element state must be appears, disappears, enabled, or focused.");
                check = () =>
                {
                    var roots = new List<nint> { target.Handle };
                    if (DesktopWindows.IsValid(target.Handle)) roots.AddRange(DesktopWindows.RelatedPopups(target.Handle, DesktopWindows.VisibleBounds(target.Handle)));
                    var match = UiaSnapshot.Find(roots, selector, selector.Index + 1, TimeSpan.FromMilliseconds(900), main: target.Handle).ElementAtOrDefault(selector.Index);
                    return state switch
                    {
                        "disappears" => (match is null, match is null ? $"{selector} is gone" : $"{selector} still present"),
                        "enabled" => (match is { Enabled: true }, match is null ? $"{selector} not found" : $"{selector} enabled={match.Enabled}"),
                        "focused" => (match is { Focused: true }, match is null ? $"{selector} not found" : $"{selector} focused={match.Focused}"),
                        _ => (match is not null, match is null ? $"{selector} not found" : $"{selector} present")
                    };
                };
                break;
            }
            case "window":
            {
                var title = Str(condition, "title_contains");
                var app = Str(condition, "app");
                if (title is null && app is null) throw new ArgumentException("window conditions need title_contains and/or app.");
                state ??= "appears";
                check = () =>
                {
                    var match = DesktopWindows.Enumerate().FirstOrDefault(window =>
                        (title is null || window.Title.Contains(title, StringComparison.OrdinalIgnoreCase)) &&
                        (app is null || DesktopWindows.MatchesApp(window.App, app)) && !CaptureMask.IsSecretWindow(window.Handle, window.App));
                    return state == "disappears"
                        ? (match is null, match is null ? "window gone" : $"window still open (id {match.Handle})")
                        : (match is not null, match is null ? "no matching window" : $"window {match.Handle.ToInt64()} \"{UiaSnapshot.Clip(match.Title, 60)}\" ({match.App})");
                };
                break;
            }
            case "title":
            {
                if (!target.IsWindow) throw new ArgumentException("title conditions need a window target.");
                var text = RequiredString(condition, "title_contains");
                check = () =>
                {
                    var current = DesktopWindows.IsValid(target.Handle) ? DesktopWindows.Title(target.Handle) : "";
                    var contains = current.Contains(text, StringComparison.OrdinalIgnoreCase);
                    return (state == "not_contains" ? !contains : contains, $"title \"{UiaSnapshot.Clip(current, 80)}\"");
                };
                break;
            }
            case "screen":
            {
                state ??= "stable";
                var stableMs = Int(condition, "stable_ms", 400, 50, 10000);
                var baseline = QuickSignature(target, _settings.Current, context.SessionId);
                var last = baseline;
                var stableSince = Environment.TickCount64;
                check = () =>
                {
                    var current = QuickSignature(target, _settings.Current, context.SessionId);
                    var size = new Size(FrameCapture.SignatureWidth, FrameCapture.SignatureHeight);
                    if (state == "changed")
                    {
                        var diff = FrameCapture.Compare(baseline, current, size);
                        return (diff.Cells > 3, $"changed {diff.Ratio:P0}");
                    }
                    if (FrameCapture.Compare(last, current, size).Cells > 3) stableSince = Environment.TickCount64;
                    last = current;
                    var quiet = Environment.TickCount64 - stableSince;
                    return (quiet >= stableMs, $"stable for {quiet} ms");
                };
                break;
            }
            default:
                throw new ArgumentException("condition.type must be element, window, title, or screen.");
        }
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var (met, detail) = check();
            if (met) return new WaitOutcome(true, timer.ElapsedMilliseconds, detail);
            if (timer.ElapsedMilliseconds >= timeout)
                return new WaitOutcome(false, timer.ElapsedMilliseconds, $"Timed out after {timeout} ms: {detail}");
            if (ct.WaitHandle.WaitOne(type == "screen" ? 60 : 150)) ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>
    /// A coarse signature of what an observation would show, masked the same way so that ungranted windows neither
    /// trip the drift check nor leak their activity through effect.
    /// </summary>
    private static byte[] QuickSignature(Target target, UiSettings settings, string? sessionId)
    {
        using var frame = Capture(target, settings, sessionId, "auto");
        return FrameCapture.Signature(frame.Bitmap);
    }

    private sealed record Visual(byte[] Signature, GrayFrame Gray, string Backend);

    private sealed record EffectOutcome(object Body, bool? Changed);

    private static FrameImage Capture(Target target, UiSettings settings, string? sessionId, string mode)
    {
        using var dpi = DpiScope.Enter();
        if (target.IsWindow && !DesktopWindows.IsValid(target.Handle))
            throw new AgentRequestException("WINDOW_CLOSED", "The target window closed.");
        return target.IsWindow
            ? FrameCapture.CaptureWindow(target.Handle, DesktopWindows.VisibleBounds(target.Handle), mode, settings, sessionId)
            : FrameCapture.CaptureScreen(target.Frame, settings, sessionId);
    }

    /// <summary>A masked capture as signature and gray frame; null when this capture mode cannot render the window right now.</summary>
    private static Visual? TrySample(Target target, UiSettings settings, string? sessionId, string mode)
    {
        try
        {
            using var frame = Capture(target, settings, sessionId, mode);
            return new Visual(FrameCapture.Signature(frame.Bitmap), GrayFrame.From(frame), frame.Backend);
        }
        catch (InvalidOperationException ex) when (ex is not AgentRequestException) { return null; }
        // Screen copies fail while the secure desktop (UAC, Ctrl+Alt+Del) is up; skip the comparison rather than the run.
        catch (System.Runtime.InteropServices.ExternalException) { return null; }
    }

    /// <summary>
    /// What changed after the steps. Waits first for the app to react (input is handled, the busy cursor clears) and only
    /// then for the screen to settle, so a slow app is not reported as "no change"; lets the model skip a screenshot.
    /// </summary>
    private EffectOutcome Effect(Run run, Visual? before, HashSet<nint> windowsBefore, string? titleBefore, int settleMs, int reactMs)
    {
        var timer = Stopwatch.StartNew();
        var target = run.Target;
        object[] Fresh() => DesktopWindows.Enumerate()
            .Where(window => !windowsBefore.Contains(window.Handle) && !ComputerUseAppPolicy.IsDenied(run.Settings, window.App) &&
                !CaptureMask.IsSecretApp(window.App))
            .Take(5).Select(WindowJson).ToArray();
        object Closed()
        {
            var fresh = Fresh();
            return new { changed = true, window_closed = true, new_windows = fresh.Length == 0 ? null : fresh, foreground = Foreground(run, null) };
        }
        if (target.IsWindow && !DesktopWindows.IsValid(target.Handle)) return new EffectOutcome(Closed(), true);
        if (target.IsWindow) DesktopWindows.WaitForIdle(target.Handle, 250);
        reactMs = Math.Min(reactMs, settleMs);
        var mode = before is null ? "auto" : before.Backend == "print_window" ? "window" : "screen";
        var size = new Size(FrameCapture.SignatureWidth, FrameCapture.SignatureHeight);
        byte[]? last = null;
        FrameImage? lastFrame = null;
        bool settled = false, reacted = false, busy = false;
        try
        {
            while (true)
            {
                run.Ct.ThrowIfCancellationRequested();
                FrameImage frame;
                try { frame = Capture(target, run.Settings, run.Context.SessionId, mode); }
                catch (AgentRequestException ex) when (ex.Code == "WINDOW_CLOSED") { return new EffectOutcome(Closed(), true); }
                lastFrame?.Dispose();
                lastFrame = frame;
                var current = FrameCapture.Signature(frame.Bitmap);
                if (!reacted)
                    reacted = (before is not null && FrameCapture.Compare(before.Signature, current, size).Cells > 3) ||
                        (target.IsWindow && DesktopWindows.Title(target.Handle) != titleBefore) ||
                        DesktopWindows.Enumerate().Any(window => !windowsBefore.Contains(window.Handle));
                var stable = last is not null && FrameCapture.Compare(last, current, size).Cells <= 3;
                last = current;
                busy = DesktopWindows.CursorBusy();
                if (stable && !busy && (reacted || timer.ElapsedMilliseconds >= reactMs))
                {
                    settled = true;
                    break;
                }
                if (timer.ElapsedMilliseconds >= settleMs) break;
                if (run.Ct.WaitHandle.WaitOne(60)) run.Ct.ThrowIfCancellationRequested();
            }
            var diff = before is null ? (0d, 0, (Rectangle?)null) : FrameCapture.Compare(before.Signature, last!, run.Observation.ImageSize);
            double? nearPointer = null;
            if (before is not null && run.LastPointer is { } pointer && lastFrame is not null && lastFrame.Frame.Contains(pointer))
            {
                var after = GrayFrame.From(lastFrame);
                if (after.Comparable(before.Gray))
                {
                    var local = GrayFrame.Diff(before.Gray, after, GrayFrame.TargetPatch(pointer, null, DesktopWindows.DpiScale(pointer)));
                    if (local.Total > 0) nearPointer = Math.Round(local.Changed / (double)local.Total, 3);
                }
            }
            var focus = UiaSnapshot.Focused();
            if (focus is not null && !MayReveal(run, focus)) focus = null;
            var title = target.IsWindow ? DesktopWindows.Title(target.Handle) : null;
            var fresh = Fresh();
            var changed = reacted || diff.Item2 > 3 || fresh.Length > 0 || (title is not null && title != titleBefore);
            return new EffectOutcome(new
            {
                changed,
                visual_change = Math.Round(diff.Item1, 3),
                changed_region = diff.Item3 is { } region ? new[] { region.X, region.Y, region.Width, region.Height } : null,
                near_pointer = nearPointer,
                settled,
                settle_ms = timer.ElapsedMilliseconds,
                busy = busy ? true : (bool?)null,
                title = title is not null && title != titleBefore ? title : null,
                focused = focus is null ? null : new { role = focus.Role, name = focus.Name.Length == 0 ? null : UiaSnapshot.Clip(focus.Name, 80), value = focus.Value is null || focus.Password ? null : UiaSnapshot.Clip(focus.Value, 120) },
                foreground = Foreground(run, target),
                new_windows = fresh.Length == 0 ? null : fresh,
                note = !changed
                    ? "No visible change. Do not assume it worked and do not repeat it blindly: observe, wait_for what you expect, or try another way."
                    : busy ? "The app still shows a busy cursor; wait_for the element or a stable screen before the next step." : null
            }, before is null ? null : changed);
        }
        finally { lastFrame?.Dispose(); }
    }

    /// <summary>
    /// Focused-element text is reported only for the target process or an application the screenshot would show
    /// unmasked; a wait-only display batch must not read fields of ungranted or denied applications.
    /// </summary>
    private static bool MayReveal(Run run, UiaNode node)
    {
        uint pid;
        try { pid = (uint)node.Element.Current.ProcessId; }
        catch (Exception ex) when (UiaSnapshot.IsUiaFailure(ex)) { return false; }
        if (run.Target.IsWindow && pid == run.Target.Pid) return true;
        try { return CaptureMask.Shows(run.Settings, run.Context.SessionId, DesktopWindows.AppName(pid)); }
        catch (ArgumentException) { return false; }
    }

    private static object? Foreground(Run run, Target? target)
    {
        var handle = CuNative.GetForegroundWindow();
        if (handle == 0) return null;
        if (target is { IsWindow: true } && (handle == target.Handle || DesktopWindows.ProcessId(handle) == target.Pid)) return null;
        try
        {
            var window = DesktopWindows.Describe(handle);
            return ComputerUseAppPolicy.IsDenied(run.Settings, window.App) || CaptureMask.IsSecretWindow(handle, window.App)
                ? new { app = "(protected application)" } : WindowJson(window);
        }
        catch (ArgumentException) { return null; }
    }

    // ---- annotations ----

    private object Annotate(JsonElement args, Target target, ComputerUseObservation<UiaNode>? observation, AgentExecutionContext context)
    {
        if (!_overlay.Available) throw new InvalidOperationException("The on-screen overlay is unavailable in this desktop session.");
        if (!args.TryGetProperty("shapes", out var shapesNode) || shapesNode.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("annotate needs shapes: [{type, ...}].");
        var shapes = new List<OverlayShape>();
        foreach (var shape in shapesNode.EnumerateArray())
        {
            if (shapes.Count >= 30) throw new ArgumentException("annotate accepts at most 30 shapes.");
            shapes.Add(ReadShape(shape, target, observation));
        }
        var duration = Int(args, "duration_ms", 8000, 0, 600000);
        if (duration == 0) duration = 600000;
        _overlay.Show(context.IsolationScopeId, shapes, duration, Bool(args, "replace", true));
        return new { shown = shapes.Count, duration_ms = duration };
    }

    private static OverlayShape ReadShape(JsonElement shape, Target target, ComputerUseObservation<UiaNode>? observation)
    {
        var kind = RequiredString(shape, "type");
        if (kind is not ("circle" or "rect" or "arrow" or "point" or "text" or "path"))
            throw new ArgumentException("shape type must be circle, rect, arrow, point, text, or path.");
        var color = ParseColor(Str(shape, "color"), kind switch { "rect" => "#3B82F6", "arrow" => "#F59E0B", "point" => "#22D3EE", "text" => "#A78BFA", _ => "#EF4444" });
        var thickness = Int(shape, "thickness", 3, 1, 12);
        var text = Str(shape, "text") is { } value ? UiaSnapshot.Clip(value, 300) : null;
        Point Image(JsonElement node, string name)
        {
            if (observation is null) throw new ArgumentException("Shapes with coordinates need observation_id so screenshot pixels can be mapped to the screen.");
            var point = ReadPoint(node, name);
            var size = observation.ImageSize;
            if (point.X < -50 || point.Y < -50 || point.X > size.Width + 50 || point.Y > size.Height + 50)
                throw new ArgumentException($"{name} is outside the screenshot.");
            return observation.ToScreen(point);
        }
        Rectangle? element = null;
        if (Has(shape, "element_index"))
        {
            if (observation is null) throw new ArgumentException("element_index needs observation_id.");
            var node = ElementFor(shape.GetProperty("element_index"), observation);
            var rect = node.Element.Current.BoundingRectangle;
            element = rect.IsEmpty ? node.Bounds : Rectangle.FromLTRB((int)rect.Left, (int)rect.Top, (int)rect.Right, (int)rect.Bottom);
        }
        else if (ReadSelector(shape, "target") is { } selector)
        {
            var node = ResolveSelector(selector, target);
            var rect = node.Element.Current.BoundingRectangle;
            element = rect.IsEmpty ? node.Bounds : Rectangle.FromLTRB((int)rect.Left, (int)rect.Top, (int)rect.Right, (int)rect.Bottom);
        }
        Rectangle box = Rectangle.Empty;
        if (Has(shape, "box"))
        {
            if (observation is null) throw new ArgumentException("box needs observation_id.");
            var image = ReadBox(shape.GetProperty("box"), "box");
            var a = observation.ToScreen(image.Location);
            var b = observation.ToScreen(new Point(image.Right, image.Bottom));
            box = Rectangle.FromLTRB(a.X, a.Y, b.X, b.Y);
        }
        Point? at = Has(shape, "coordinate") ? Image(shape.GetProperty("coordinate"), "coordinate") : null;
        var scale = observation?.Scale ?? 1;
        var radius = (int)Math.Round(Int(shape, "radius", 28, 4, 600) / scale);
        switch (kind)
        {
            case "circle":
                box = element is { } e ? Rectangle.Inflate(e, 10, 10) : !box.IsEmpty ? box
                    : at is { } c ? new Rectangle(c.X - radius, c.Y - radius, radius * 2, radius * 2)
                    : throw new ArgumentException("circle needs element_index, target, box, or coordinate.");
                return new OverlayShape(kind, box, [], text, color, thickness) { FontSize = Int(shape, "font_size", 16, 10, 48) };
            case "rect":
                box = element is { } r ? Rectangle.Inflate(r, 4, 4) : !box.IsEmpty ? box : throw new ArgumentException("rect needs element_index, target, or box.");
                return new OverlayShape(kind, box, [], text, color, thickness) { FontSize = Int(shape, "font_size", 16, 10, 48) };
            case "point":
            {
                var point = element is { } p ? new Point(p.Left + p.Width / 2, p.Top + p.Height / 2) : at ?? throw new ArgumentException("point needs element_index, target, or coordinate.");
                return new OverlayShape(kind, Rectangle.Empty, [point], text, color, thickness) { FontSize = Int(shape, "font_size", 16, 10, 48) };
            }
            case "arrow":
            {
                var head = Has(shape, "to") ? Image(shape.GetProperty("to"), "to")
                    : element is { } h ? new Point(h.Left + h.Width / 2, h.Top) : throw new ArgumentException("arrow needs to, element_index, or target.");
                var tail = at ?? new Point(head.X - (int)(110 / scale), head.Y - (int)(90 / scale));
                return new OverlayShape(kind, Rectangle.Empty, [tail, head], text, color, thickness) { FontSize = Int(shape, "font_size", 16, 10, 48) };
            }
            case "path":
            {
                if (!Has(shape, "points")) throw new ArgumentException("path needs points [[x,y],...].");
                var points = shape.GetProperty("points").EnumerateArray().Select(item => Image(item, "points")).ToArray();
                if (points.Length is < 2 or > 200) throw new ArgumentException("path needs 2..200 points.");
                return new OverlayShape(kind, Rectangle.Empty, points, text, color, thickness);
            }
            default:
            {
                if (text is null) throw new ArgumentException("text shapes need text.");
                var point = at ?? (element is { } t ? new Point(t.Left, t.Bottom + 8) : !box.IsEmpty ? box.Location
                    : throw new ArgumentException("text needs coordinate, element_index, target, or box."));
                return new OverlayShape(kind, Rectangle.Empty, [point], text, color, thickness)
                {
                    FontSize = Int(shape, "font_size", 18, 10, 48),
                    Background = Str(shape, "background") is { } background ? ParseColor(background, "#1E1B2E") : null,
                    TextColor = Str(shape, "text_color") is { } foreground ? ParseColor(foreground, "#FFFFFF") : null
                };
            }
        }
    }

    internal static Color ParseColor(string? value, string fallback)
    {
        var text = (value ?? fallback).Trim();
        var named = text.ToLowerInvariant() switch
        {
            "red" => "#EF4444", "green" => "#22C55E", "blue" => "#3B82F6", "yellow" => "#FACC15", "orange" => "#F97316",
            "purple" => "#A855F7", "pink" => "#EC4899", "cyan" => "#22D3EE", "white" => "#FFFFFF", "black" => "#000000",
            "gray" or "grey" => "#9CA3AF", _ => text
        };
        if (!named.StartsWith('#') || named.Length is not (4 or 7 or 9) || !named[1..].All(char.IsAsciiHexDigit))
            throw new ArgumentException("color must be a name (red, green, blue, yellow, orange, purple, pink, cyan, white, black, gray) or #RGB/#RRGGBB/#AARRGGBB.");
        var hex = named[1..];
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => new string(c, 2)));
        var argb = uint.Parse(hex.Length == 6 ? "FF" + hex : hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Color.FromArgb(unchecked((int)argb));
    }
}
