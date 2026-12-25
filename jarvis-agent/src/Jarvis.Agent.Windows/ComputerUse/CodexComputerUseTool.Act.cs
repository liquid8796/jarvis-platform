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
        "STALE_ELEMENT", "CANCELLED_BY_USER", "ELEVATED_TARGET", "WINDOW_CLOSED", "APP_NOT_GRANTED", "TIME_BUDGET"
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
        public IUserInputScope Input { get; set; } = NullUserInputMonitor.Instance.Begin();
        public List<string> Notes { get; } = [];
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
        using var dpi = DpiScope.Enter();
        var coordinates = plans.Any(plan => plan.UsesCoordinates);
        var observation = BeginAction(args, context, target, coordinates);
        var wantEffect = Bool(args, "effect", true);
        var settleMs = Int(args, "settle_ms", returnState == "none" ? 300 : 800, 0, 5000);
        var run = new Run
        {
            Target = target,
            Observation = observation,
            Speed = SpeedProfile.Parse(Str(args, "speed")),
            Context = context,
            Settings = _settings.Current,
            Ct = ct,
            Visualize = Bool(args, "visualize", false)
        };
        byte[]? before = null;
        if (wantEffect || coordinates) before = QuickSignature(target, run.Settings, context.SessionId);
        if (coordinates && observation.Signature is { } shot && before is not null)
        {
            var drift = FrameCapture.Compare(shot, before, observation.ImageSize);
            if (drift.Ratio > 0.3)
                throw new AgentRequestException("STALE_OBSERVATION",
                    $"The screen changed since the screenshot ({drift.Ratio:P0} of the frame). Observe again before using coordinates.");
        }
        var windowsBefore = DesktopWindows.Enumerate().Select(window => window.Handle).ToHashSet();
        var titleBefore = target.IsWindow ? DesktopWindows.Title(target.Handle) : null;

        var results = new List<object>();
        object? firstResult = null;
        var completed = 0;
        var failures = 0;
        string? status = null;
        object? error = null;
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
                        error = new { step = i, code = "TIME_BUDGET", message = "The call reached its 90 s budget; the remaining steps were not run." };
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
                        or System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
                    {
                        failures++;
                        var code = (ex as AgentRequestException)?.Code ?? (ex is ElementNotAvailableException ? "STALE_ELEMENT" : "STEP_FAILED");
                        var message = ex is AgentRequestException && ex.Message.StartsWith(code + ": ", StringComparison.Ordinal)
                            ? ex.Message[(code.Length + 2)..] : ex.Message;
                        results.Add(new { i, action = plan.Action, ok = false, ms = stepTimer.ElapsedMilliseconds, code, error = message });
                        error = new { step = i, code, message };
                        // Esc twice outranks everything; a cancelled review keeps its "do not retry" outcome.
                        if (Interrupted(input, ct) is { } takeover && (takeover.Status == "stopped" || code != "CANCELLED_BY_USER"))
                        {
                            (status, error) = takeover;
                            break;
                        }
                        if (code == "CANCELLED_BY_USER") { status = "cancelled_by_user"; break; }
                        if (Bool(args, "stop_on_error", true) || FatalCodes.Contains(code)) { status = "failed"; break; }
                    }
                    var delay = Int(plan.Args, "delay_ms", 0, 0, 10000) + (i + 1 < plans.Length ? run.Speed.StepDelayMs : 0);
                    if (delay > 0 && ct.WaitHandle.WaitOne(delay)) ct.ThrowIfCancellationRequested();
                    if (i + 1 < plans.Length && i % 8 == 7) ShowStatus(run);
                }
                // Esc twice during the final step still has to stop Jarvis.
                if (status is null && input.Check() == UserInterrupt.EmergencyStop && Interrupted(input, ct) is { } late)
                    (status, error) = late;
            }
            finally { DesktopInput.ReleaseAll(); }
        }
        status ??= failures == 0 ? "completed" : completed == 0 ? "failed" : "partial";

        object? effect = null;
        if (wantEffect)
        {
            try { effect = Effect(run, before, windowsBefore, titleBefore, settleMs); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            {
                effect = new { unavailable = ex.Message };
            }
        }
        Observed? state = null;
        // Once the user has taken over, restoring or re-activating the target for a fresh observation would fight them.
        var userTookOver = status is "interrupted_by_user" or "stopped" or "cancelled_by_user" || ct.IsCancellationRequested;
        if (returnState != "none" && userTookOver)
            run.Notes.Add("No state was captured because the user took over; observe again once they are done.");
        else if (returnState != "none" && (!target.IsWindow || DesktopWindows.IsValid(target.Handle)))
        {
            try { state = Observe(target, context, StateOptions(args, returnState)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { run.Notes.Add("state unavailable: " + ex.Message); }
        }
        var images = state?.Image is null ? null : new[] { state.Image };
        if (!batch)
        {
            if (status != "completed")
                return new ToolReply(JsonSerializer.Serialize(new { status, error, effect, state = state?.Body, notes = Notes(run), elapsed_ms = timer.ElapsedMilliseconds },
                    WireJson.Options), true, images);
            return new ToolReply(JsonSerializer.Serialize(new
            {
                action_result = firstResult,
                effect,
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
            effect,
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

    private ComputerUseObservation<UiaNode> BeginAction(JsonElement args, AgentExecutionContext context, Target target, bool requireScreenshot)
    {
        var observationId = RequiredString(args, "observation_id");
        if (target.IsWindow && !DesktopWindows.IsValid(target.Handle))
            throw new AgentRequestException("WINDOW_CLOSED", "The window no longer exists. Call list_windows.");
        var observation = _observations.RequireCurrent(context.IsolationScopeId, target.Key, observationId, CurrentBounds(target),
            Str(args, "screenshot_id"), requireScreenshot);
        // Consume before dispatch: once input begins the outcome is uncertain even if a later step fails.
        _observations.Consume(observation);
        return observation;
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
        ReviewIfSensitive(run, label, button == MouseButton.Right ? "right-click" : count == 2 ? "double-click" : "click", point);
        if (run.Visualize) _overlay.Flash(point, Caption(plan.Action, label));
        DesktopInput.Click(point, button, count, modifiers, run.Speed, run.Ct);
        return new { at = ImagePoint(run, point), element = Describe(label) };
    }

    private object Move(StepPlan plan, Run run)
    {
        var (point, node) = ResolvePoint(plan.Args, run, "", required: true);
        PrepareForPointer(run, point, InputNeed.Pointer, "move");
        if (run.Visualize) _overlay.Flash(point, null);
        DesktopInput.MoveTo(point, run.Speed, run.Ct);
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
        }
        else
        {
            var (from, _) = ResolvePoint(step, run, "", required: true);
            var (to, _) = ResolvePoint(step, run, "to_", required: true);
            path = [from, to];
        }
        PrepareForPointer(run, path[0], InputNeed.FullMouse, "drag");
        VerifyPointTarget(run, path[^1], InputNeed.FullMouse);
        if (run.Visualize) _overlay.Show("~flash", [new OverlayShape("path", Rectangle.Empty, [.. path], null, Color.FromArgb(230, 56, 189, 248), 3)], 900, false);
        DesktopInput.Drag(path, ParseButton(Str(step, "button")), ParseModifiers(step), run.Speed, run.Ct);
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
        return new { at = ImagePoint(run, point), notches_x = clicksX, notches_y = -clicksY, element = Describe(node) };
    }

    // ---- keyboard steps ----

    private object PressKey(StepPlan plan, Run run)
    {
        var repeat = Int(plan.Args, "repeat", 1, 1, 100);
        var hold = Int(plan.Args, "hold_ms", 0, 0, 10000);
        PrepareForKeyboard(run);
        foreach (var (text, keys) in plan.Chords)
            if (SensitiveActions.ForChord(KeyChord.Canonical(keys)) is { } reason) Review(run, $"press {text}", reason, FocusAnchor(run));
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
        if (run.Visualize) _overlay.Flash(FocusAnchor(run), "type");
        var pasted = false;
        if (method == "paste" || (method == "auto" && text.Length >= 200 && ClipboardWriteAllowed(run.Context.SessionId)))
        {
            pasted = DesktopInput.TryPaste(text, run.Ct, () => KeyboardGuard(run));
            if (!pasted && method == "paste") run.Notes.Add("The clipboard held non-text or privacy-marked data, so the text was typed instead of pasted.");
        }
        if (!pasted) DesktopInput.TypeText(text, run.Speed, run.Ct, () => KeyboardGuard(run));
        return new { typed = text.Length, method = pasted ? "paste" : "keys", into = Describe(node) };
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
        if (run.Target.IsWindow)
        {
            if (!DesktopWindows.ForegroundBelongsTo(run.Target.Handle))
                throw new AgentRequestException("FOREGROUND_LOST", "Focus left the target window, so Jarvis stopped sending keys. Observe again.");
            return;
        }
        if (ComputerUseGrants.CheckForeground(run.Settings, run.Context.SessionId, InputNeed.Keyboard) is { } refusal)
            throw new AgentRequestException("APP_NOT_GRANTED", refusal);
        var foreground = CuNative.GetForegroundWindow();
        if (foreground != 0 && DesktopWindows.IsHigherIntegrity(DesktopWindows.ProcessId(foreground)))
            throw new AgentRequestException("ELEVATED_TARGET", $"'{SafeApp(foreground)}' runs as administrator; Windows blocks Jarvis' input.");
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
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern setter && !setter.Current.IsReadOnly)
            setter.SetValue(value);
        else if (element.TryGetCurrentPattern(RangeValuePattern.Pattern, out var rangePattern) && rangePattern is RangeValuePattern range &&
                 double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            range.SetValue(number);
        else
            throw new AgentRequestException("PATTERN_UNSUPPORTED", "The element does not accept set_value. Click it and use type_text instead.");
        return new { element_index = node.Index >= 0 ? node.Index : (int?)null, element = Describe(node), value = UiaSnapshot.Clip(value, 80) };
    }

    private object Secondary(StepPlan plan, Run run)
    {
        var (_, node) = ResolvePoint(plan.Args, run, "", required: true, elementOnly: true);
        var operation = RequiredString(plan.Args, "secondary_action").ToLowerInvariant();
        EnsureNotElevated(run);
        var element = node!.Element;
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
                ReviewIfSensitive(run, node, "invoke", ClickablePointOrCenter(node));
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
        return new { secondary_action = operation, element = Describe(node), pending = pending ? true : (bool?)null };

        static bool Do(Action action) { action(); return true; }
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
        var text = DesktopInput.OnSta(() => System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText()
            : System.Windows.Clipboard.ContainsFileDropList() ? "[files] " + string.Join("; ", System.Windows.Clipboard.GetFileDropList().Cast<string>())
            : System.Windows.Clipboard.ContainsImage() ? "[the clipboard holds an image]" : "");
        return new { text = text.Length > 20000 ? text[..20000] + "…" : text, length = text.Length };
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
            var node = ResolveSelector(selector, run.Target);
            return (elementOnly ? Point.Empty : ClickablePoint(node), node);
        }
        if (elementOnly) throw new ArgumentException($"Provide {prefix}element_index or {prefix}target.");
        if (Has(step, prefix + "coordinate"))
            return (CoordinateToScreen(ReadPoint(step.GetProperty(prefix + "coordinate"), prefix + "coordinate"), run), null);
        if (!required)
        {
            var frame = run.Target.IsWindow ? DesktopWindows.VisibleBounds(run.Target.Handle) : run.Target.Frame;
            return (new Point(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2), null);
        }
        throw new ArgumentException($"Provide {prefix}element_index, {prefix}target, or {prefix}coordinate.");
    }

    private static Point CoordinateToScreen(Point image, Run run)
    {
        var size = run.Observation.ImageSize;
        if (image.X < 0 || image.Y < 0 || image.X >= size.Width || image.Y >= size.Height)
            throw new ArgumentException($"coordinate [{image.X},{image.Y}] is outside the {size.Width}x{size.Height} screenshot.");
        if (run.Target.IsWindow && DesktopWindows.VisibleBounds(run.Target.Handle) != run.Observation.Bounds)
            throw new AgentRequestException("STALE_OBSERVATION", "The window moved or resized after the screenshot. Observe again.");
        return run.Observation.ToScreen(image);
    }

    private static UiaNode ElementFor(JsonElement indexNode, ComputerUseObservation<UiaNode> observation)
    {
        if (indexNode.ValueKind != JsonValueKind.Number || !indexNode.TryGetInt32(out var index)) throw new ArgumentException("element_index must be an integer.");
        if (observation.Elements.Count == 0)
            throw new ArgumentException("This observation has no elements. Observe with include_text:true (or use find), or use target selectors.");
        if (index < 0 || index >= observation.Elements.Count)
            throw new ArgumentException($"element_index {index} is outside this observation's {observation.Elements.Count} elements.");
        var node = observation.Elements[index];
        try { _ = node.Element.Current.ProcessId; }
        catch (Exception ex) when (UiaSnapshot.IsUiaFailure(ex))
        {
            throw new AgentRequestException("STALE_ELEMENT", $"Element {index} ({node.Role} \"{UiaSnapshot.Clip(node.Name, 40)}\") no longer exists. Observe again or use a target selector.");
        }
        return node;
    }

    private static UiaNode ResolveSelector(UiaSelector selector, Target target)
    {
        if (!target.IsWindow) throw new ArgumentException("target selectors need a window target.");
        var roots = new List<nint> { target.Handle };
        roots.AddRange(DesktopWindows.RelatedPopups(target.Handle, DesktopWindows.VisibleBounds(target.Handle)));
        var matches = UiaSnapshot.Find(roots, selector, selector.Index + 1, TimeSpan.FromSeconds(3));
        if (matches.Count > selector.Index) return matches[selector.Index];
        var suggestions = UiaSnapshot.Suggestions(roots, selector);
        throw new AgentRequestException("ELEMENT_NOT_FOUND", $"No element matches {selector}." +
            (suggestions.Count > 0 ? " Closest: " + string.Join("; ", suggestions) : ""));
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

    private void ReviewIfSensitive(Run run, UiaNode? node, string verb, Point anchor)
    {
        if (node is null || SensitiveActions.ForElement(node.Name, node.AutomationId) is not { } reason) return;
        var label = node.Name.Length > 0 ? node.Name : node.AutomationId ?? node.Role;
        var box = node.Bounds.IsEmpty ? new Rectangle(anchor.X - 20, anchor.Y - 12, 40, 24) : Rectangle.Inflate(node.Bounds, 4, 4);
        Review(run, $"{verb} \"{UiaSnapshot.Clip(label, 40)}\"", reason, box);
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

    private static int[] ImagePoint(Run run, Point screen)
    {
        var observation = run.Observation;
        return [(int)Math.Round((screen.X - observation.Frame.Left) * observation.Scale), (int)Math.Round((screen.Y - observation.Frame.Top) * observation.Scale)];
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
                    var match = UiaSnapshot.Find(roots, selector, selector.Index + 1, TimeSpan.FromMilliseconds(900)).ElementAtOrDefault(selector.Index);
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
                        (app is null || DesktopWindows.MatchesApp(window.App, app)));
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
        using var dpi = DpiScope.Enter();
        if (target.IsWindow && !DesktopWindows.IsValid(target.Handle))
            throw new AgentRequestException("WINDOW_CLOSED", "The target window closed.");
        using var frame = target.IsWindow
            ? FrameCapture.CaptureWindow(target.Handle, DesktopWindows.VisibleBounds(target.Handle), "auto", settings, sessionId)
            : FrameCapture.CaptureScreen(target.Frame, settings, sessionId);
        return FrameCapture.Signature(frame.Bitmap);
    }

    /// <summary>What changed after the steps, measured once the screen settles: lets the model skip a screenshot.</summary>
    private object Effect(Run run, byte[]? before, HashSet<nint> windowsBefore, string? titleBefore, int settleMs)
    {
        var timer = Stopwatch.StartNew();
        var target = run.Target;
        var fresh = DesktopWindows.Enumerate()
            .Where(window => !windowsBefore.Contains(window.Handle) && !ComputerUseAppPolicy.IsDenied(run.Settings, window.App))
            .Take(5).Select(WindowJson).ToArray();
        if (target.IsWindow && !DesktopWindows.IsValid(target.Handle))
            return new { window_closed = true, new_windows = fresh.Length == 0 ? null : fresh, foreground = Foreground(run, null) };
        byte[]? last = null;
        var settled = false;
        var size = new Size(FrameCapture.SignatureWidth, FrameCapture.SignatureHeight);
        while (true)
        {
            var current = QuickSignature(target, run.Settings, run.Context.SessionId);
            if (last is not null && FrameCapture.Compare(last, current, size).Cells <= 3)
            {
                settled = true;
                last = current;
                break;
            }
            last = current;
            if (timer.ElapsedMilliseconds >= settleMs) break;
            Thread.Sleep(70);
        }
        var diff = before is null ? (0d, 0, (Rectangle?)null) : FrameCapture.Compare(before, last, run.Observation.ImageSize);
        var focus = UiaSnapshot.Focused();
        if (focus is not null && !MayReveal(run, focus)) focus = null;
        var title = target.IsWindow ? DesktopWindows.Title(target.Handle) : null;
        return new
        {
            visual_change = Math.Round(diff.Item1, 3),
            changed_region = diff.Item3 is { } region ? new[] { region.X, region.Y, region.Width, region.Height } : null,
            settled,
            settle_ms = timer.ElapsedMilliseconds,
            title = title is not null && title != titleBefore ? title : null,
            focused = focus is null ? null : new { role = focus.Role, name = focus.Name.Length == 0 ? null : UiaSnapshot.Clip(focus.Name, 80), value = focus.Value is null ? null : UiaSnapshot.Clip(focus.Value, 120) },
            foreground = Foreground(run, target),
            new_windows = fresh.Length == 0 ? null : fresh
        };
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
            return ComputerUseAppPolicy.IsDenied(run.Settings, window.App) ? new { app = "(protected application)" } : WindowJson(window);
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
