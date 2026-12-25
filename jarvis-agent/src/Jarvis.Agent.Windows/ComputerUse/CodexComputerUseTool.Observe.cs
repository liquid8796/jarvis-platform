using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using Jarvis.Agent.Core;
using Jarvis.Agent.Windows.ComputerUse;
using Jarvis.Protocol;
using JarvisCode.App.Services;

namespace Jarvis.Agent.Windows;

public sealed partial class CodexComputerUseTool
{
    internal sealed record ObserveOptions(bool Screenshot, bool Text, int MaxNodes, string Filter, string Format, int MaxTextChars,
        bool Marks, int MaxImageSize, string ImageFormat, int Quality, string Capture, bool Activate);

    private sealed record Observed(ComputerUseObservation<UiaNode> Observation, JsonElement Body, WireImage? Image);

    internal static ObserveOptions ReadObserveOptions(JsonElement args, bool screenshot = true, bool text = false)
    {
        static string OneOf(string? value, string fallback, params string[] allowed) =>
            value is null ? fallback : allowed.Contains(value) ? value : throw new ArgumentException($"Expected one of {string.Join(", ", allowed)}.");
        return new ObserveOptions(
            Bool(args, "include_screenshot", screenshot),
            Bool(args, "include_text", text),
            Int(args, "max_nodes", 400, 1, 2000),
            OneOf(Str(args, "tree_filter"), "named", "named", "interactive", "all"),
            OneOf(Str(args, "tree_format"), "compact", "compact", "json"),
            Int(args, "max_text_chars", 4000, 0, 50000),
            Bool(args, "annotate_elements", false),
            Int(args, "max_image_size", 1366, 256, 4096),
            OneOf(Str(args, "image_format"), "jpeg", "jpeg", "png"),
            Int(args, "image_quality", 75, 30, 95),
            OneOf(Str(args, "capture"), "auto", "auto", "window", "screen"),
            Bool(args, "activate", false));
    }

    private async Task<ToolReply> GetWindowStateAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
    {
        var target = ResolveTarget(args);
        if (!target.IsWindow) return await GetScreenStateAsync(args, context, ct).ConfigureAwait(false);
        var access = await EnsureAccessAsync(target.App, InputNeed.Pointer, AccessFlags.None, context, ct).ConfigureAwait(false);
        if (access is not null) return access;
        var observed = Observe(target, context, ReadObserveOptions(args));
        return new ToolReply(observed.Body.GetRawText(), Images: observed.Image is null ? null : [observed.Image]);
    }

    private Task<ToolReply> GetScreenStateAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target = Has(args, "display") ? ResolveTarget(args) : DefaultDisplay();
        var observed = Observe(target, context, ReadObserveOptions(args) with { Screenshot = true });
        return Task.FromResult(new ToolReply(observed.Body.GetRawText(), Images: observed.Image is null ? null : [observed.Image]));
    }

    private Target DefaultDisplay()
    {
        using var dpi = DpiScope.Enter();
        var foreground = CuNative.GetForegroundWindow();
        var displays = Displays();
        var center = Point.Empty;
        if (foreground != 0)
        {
            try
            {
                var bounds = DesktopWindows.VisibleBounds(foreground);
                center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            }
            catch (InvalidOperationException) { }
        }
        var display = displays.FirstOrDefault(item => item.Bounds.Contains(center)) ?? displays.FirstOrDefault(item => item.IsPrimary)
            ?? displays.First();
        return new Target("display", DisplayKey(display.Number), 0, "", 0, display.Number, display.Bounds);
    }

    /// <summary>Captures a fresh observation for a window or display. All native work stays on this thread.</summary>
    private Observed Observe(Target target, AgentExecutionContext context, ObserveOptions options)
    {
        var timer = Stopwatch.StartNew();
        using var dpi = DpiScope.Enter();
        var settings = _settings.Current;
        if (!target.IsWindow) return ObserveDisplay(target, context, options, settings, timer);
        var handle = target.Handle;
        if (CuNative.IsIconic(handle))
        {
            CuNative.ShowWindow(handle, CuNative.SwShowNoActivate);
            for (var i = 0; i < 20 && CuNative.IsIconic(handle); i++) Thread.Sleep(25);
            Thread.Sleep(120);
        }
        if (options.Activate) DesktopWindows.Activate(handle);
        var window = DesktopWindows.Describe(handle);
        var frame = window.Bounds;
        var scale = FrameCapture.ScaleFor(frame.Size, options.MaxImageSize);
        FrameImage? captured = null;
        try
        {
            byte[]? signature = null;
            if (options.Screenshot)
            {
                captured = FrameCapture.CaptureWindow(handle, frame, options.Capture, settings, context.SessionId);
                signature = FrameCapture.Signature(captured.Bitmap);
            }
            UiaTree? tree = null;
            if (options.Text)
                tree = UiaSnapshot.Read([handle, .. DesktopWindows.RelatedPopups(handle, frame)], options.MaxNodes, options.Filter, TimeSpan.FromSeconds(6));
            var observation = _observations.Capture(context.IsolationScopeId, handle, frame, tree?.Nodes ?? [], captured is not null,
                frame: frame, scale: scale, signature: signature);
            var (image, screenshot) = captured is null ? (null, null) : EncodeScreenshot(captured, observation, options, tree);
            var body = WireJson.Element(new
            {
                observation_id = observation.ObservationId,
                screenshot_id = observation.ScreenshotId,
                generation = observation.Generation,
                observed_at = observation.ObservedAt,
                window = WindowJson(window),
                bounds = new[] { frame.Left, frame.Top, frame.Width, frame.Height },
                screenshot,
                accessibility = tree is null ? null : Accessibility(tree, observation, options),
                truncated = tree?.Truncated ?? false,
                elapsed_ms = timer.ElapsedMilliseconds
            });
            return new Observed(observation, body, image);
        }
        finally { captured?.Dispose(); }
    }

    private Observed ObserveDisplay(Target target, AgentExecutionContext context, ObserveOptions options, UiSettings settings, Stopwatch timer)
    {
        var frame = target.Frame;
        var scale = FrameCapture.ScaleFor(frame.Size, options.MaxImageSize);
        using var captured = FrameCapture.CaptureScreen(frame, settings, context.SessionId);
        var observation = _observations.Capture(context.IsolationScopeId, target.Key, frame, [], true, frame: frame, scale: scale,
            signature: FrameCapture.Signature(captured.Bitmap));
        var (image, screenshot) = EncodeScreenshot(captured, observation, options with { Marks = false }, null);
        var windows = DesktopWindows.Enumerate()
            .Where(window => !window.Minimized && window.Bounds.IntersectsWith(frame) && !ComputerUseAppPolicy.IsDenied(settings, window.App))
            .Take(40)
            .Select(window => new
            {
                app = window.App,
                id = window.Handle.ToInt64(),
                title = window.Title,
                bounds = observation.ToImage(window.Bounds) is { } box ? new[] { box.X, box.Y, box.Width, box.Height } : null,
                foreground = window.Foreground ? true : (bool?)null
            }).ToArray();
        var display = Displays().First(item => item.Number == target.Display);
        var body = WireJson.Element(new
        {
            observation_id = observation.ObservationId,
            screenshot_id = observation.ScreenshotId,
            generation = observation.Generation,
            observed_at = observation.ObservedAt,
            display = DisplayJson(display),
            bounds = new[] { frame.Left, frame.Top, frame.Width, frame.Height },
            screenshot,
            windows,
            elapsed_ms = timer.ElapsedMilliseconds
        });
        return new Observed(observation, body, image);
    }

    private static (WireImage Image, object Metadata) EncodeScreenshot(FrameImage captured, ComputerUseObservation<UiaNode> observation,
        ObserveOptions options, UiaTree? tree)
    {
        using var resized = observation.Scale < 1 ? FrameCapture.Resize(captured.Bitmap, observation.Scale) : null;
        var image = resized ?? captured.Bitmap;
        var marks = 0;
        if (options.Marks && tree is not null)
        {
            var size = observation.ImageSize;
            var visible = tree.Nodes
                .Where(node => node.Interactive && !node.Offscreen)
                .Select(node => (node.Index, Box: observation.ToImage(node.Bounds)))
                .Where(item => item.Box is { } box && box.Right > 0 && box.Bottom > 0 && box.Left < size.Width && box.Top < size.Height)
                .Take(250)
                .Select(item => (item.Index, item.Box!.Value))
                .ToArray();
            FrameCapture.DrawMarks(image, visible);
            marks = visible.Length;
        }
        var encoded = FrameCapture.Encode(image, observation.Scale, options.ImageFormat, options.Quality);
        return (new WireImage(encoded.MimeType, encoded.Base64), new
        {
            screenshot_id = observation.ScreenshotId,
            mime_type = encoded.MimeType,
            width = encoded.Width,
            height = encoded.Height,
            scale = Math.Round(observation.Scale, 4),
            capture_backend = captured.Backend,
            masked_windows = captured.Masked > 0 ? captured.Masked : (int?)null,
            marks = marks > 0 ? marks : (int?)null,
            bytes = encoded.Base64.Length * 3 / 4
        });
    }

    private static object Accessibility(UiaTree tree, ComputerUseObservation<UiaNode> observation, ObserveOptions options)
    {
        var focused = tree.Nodes.FirstOrDefault(node => node.Focused);
        var root = tree.Nodes.FirstOrDefault()?.Element;
        Func<Rectangle, Rectangle?> toImage = observation.ToImage;
        var selected = tree.Nodes.Where(node => node.Selected).Select(node => node.Index).Take(50).ToArray();
        return new
        {
            filter = options.Filter,
            count = tree.Nodes.Count,
            truncated = tree.Truncated,
            read_ms = tree.ElapsedMs,
            tree = options.Format == "compact" ? UiaSnapshot.Compact(tree.Nodes, toImage, 60000) : null,
            element_tree = options.Format == "json" ? tree.Nodes.Select(node => UiaSnapshot.Json(node, toImage)).ToArray() : null,
            focused_element = focused is null ? null : new { element_index = focused.Index, role = focused.Role, name = focused.Name },
            selected_elements = selected.Length == 0 ? null : selected,
            selected_text = root is null ? null : UiaSnapshot.ReadSelectedText(focused, root, options.MaxTextChars),
            document_text = root is null ? null : UiaSnapshot.ReadDocumentText(focused, root, options.MaxTextChars)
        };
    }

    // ---- find / zoom / watch ----

    private async Task<ToolReply> FindAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
    {
        var target = ResolveTarget(args);
        if (!target.IsWindow) throw new ArgumentException("find needs a window target.");
        var access = await EnsureAccessAsync(target.App, InputNeed.Pointer, AccessFlags.None, context, ct).ConfigureAwait(false);
        if (access is not null) return access;
        var selector = ReadSelector(args, "target");
        var query = Str(args, "query");
        if (selector is null && string.IsNullOrWhiteSpace(query)) throw new ArgumentException("find needs target or query.");
        var max = Int(args, "max_results", 20, 1, 100);
        var timer = Stopwatch.StartNew();
        using var dpi = DpiScope.Enter();
        var window = DesktopWindows.Describe(target.Handle);
        var roots = new List<nint> { target.Handle };
        roots.AddRange(DesktopWindows.RelatedPopups(target.Handle, window.Bounds));
        IReadOnlyList<UiaNode> matches = selector is not null
            ? UiaSnapshot.Find(roots, selector, max, TimeSpan.FromSeconds(4))
            : UiaSnapshot.Read(roots, 5000, "all", TimeSpan.FromSeconds(4)).Nodes
                .Where(node => node.Name.Contains(query!, StringComparison.OrdinalIgnoreCase) ||
                               (node.Value?.Contains(query!, StringComparison.OrdinalIgnoreCase) ?? false) ||
                               (node.AutomationId?.Contains(query!, StringComparison.OrdinalIgnoreCase) ?? false))
                .OrderBy(node => node.Offscreen ? 1 : 0).ThenBy(node => node.Interactive ? 0 : 1)
                .Take(max).ToArray();
        for (var i = 0; i < matches.Count; i++)
        {
            matches[i].Index = i;
            matches[i].Depth = 0;
            matches[i].Parent = -1;
        }
        var scale = FrameCapture.ScaleFor(window.Bounds.Size, Int(args, "max_image_size", 1366, 256, 4096));
        var observation = _observations.Capture(context.IsolationScopeId, target.Handle, window.Bounds, matches, false,
            frame: window.Bounds, scale: scale);
        return Reply(new
        {
            observation_id = observation.ObservationId,
            generation = observation.Generation,
            window = WindowJson(window),
            count = matches.Count,
            matches = UiaSnapshot.Compact(matches, observation.ToImage, 30000),
            note = "element_index values refer to these matches. This observation replaced the window's previous observation; " +
                   "coordinate input still needs a screenshot observation.",
            elapsed_ms = timer.ElapsedMilliseconds
        });
    }

    private ComputerUseObservation<UiaNode> PeekObservation(JsonElement args, AgentExecutionContext context, Target target, bool requireScreenshot)
    {
        var observationId = RequiredString(args, "observation_id");
        return _observations.RequireCurrent(context.IsolationScopeId, target.Key, observationId, CurrentBounds(target),
            Str(args, "screenshot_id"), requireScreenshot);
    }

    private static Rectangle CurrentBounds(Target target) => target.IsWindow ? DesktopWindows.VisibleBounds(target.Handle) : target.Frame;

    private async Task<ToolReply> ZoomAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
    {
        var target = ResolveTarget(args);
        if (target.IsWindow)
        {
            var access = await EnsureAccessAsync(target.App, InputNeed.Pointer, AccessFlags.None, context, ct).ConfigureAwait(false);
            if (access is not null) return access;
        }
        var observation = PeekObservation(args, context, target, requireScreenshot: true);
        if (!Has(args, "region")) throw new ArgumentException("zoom requires region [x,y,width,height] in screenshot pixels.");
        var region = ReadBox(args.GetProperty("region"), "region");
        region.Intersect(new Rectangle(Point.Empty, observation.ImageSize));
        if (region.Width < 4 || region.Height < 4) throw new ArgumentException("region must overlap the screenshot.");
        using var dpi = DpiScope.Enter();
        var topLeft = observation.ToScreen(region.Location);
        var bottomRight = observation.ToScreen(new Point(region.Right, region.Bottom));
        var screen = Rectangle.FromLTRB(topLeft.X, topLeft.Y, Math.Max(topLeft.X + 1, bottomRight.X), Math.Max(topLeft.Y + 1, bottomRight.Y));
        var settings = _settings.Current;
        using var captured = target.IsWindow
            ? FrameCapture.CaptureWindow(target.Handle, observation.Frame, Str(args, "capture") ?? "auto", settings, context.SessionId)
            : FrameCapture.CaptureScreen(screen, settings, context.SessionId);
        var crop = target.IsWindow
            ? new Rectangle(screen.Left - observation.Frame.Left, screen.Top - observation.Frame.Top, screen.Width, screen.Height)
            : new Rectangle(Point.Empty, screen.Size);
        crop.Intersect(new Rectangle(Point.Empty, captured.Bitmap.Size));
        using var piece = captured.Bitmap.Clone(crop, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var max = Int(args, "max_image_size", 1600, 256, 4096);
        var scale = FrameCapture.ScaleFor(piece.Size, max);
        using var resized = scale < 1 ? FrameCapture.Resize(piece, scale) : null;
        var encoded = FrameCapture.Encode(resized ?? piece, scale, Str(args, "image_format") ?? "png", Int(args, "image_quality", 85, 30, 95));
        var factor = encoded.Width / (double)region.Width;
        return new ToolReply(JsonSerializer.Serialize(new
        {
            region = new[] { region.X, region.Y, region.Width, region.Height },
            image = new { width = encoded.Width, height = encoded.Height, mime_type = encoded.MimeType },
            zoom_factor = Math.Round(factor, 4),
            note = $"Zoom pixels are not action coordinates. screenshot_x = {region.X} + zoom_x / {factor:0.####}; screenshot_y = {region.Y} + zoom_y / {factor:0.####}."
        }, WireJson.Options), Images: [new WireImage(encoded.MimeType, encoded.Base64)]);
    }

    private async Task<ToolReply> WatchAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
    {
        var target = Has(args, "display") || Has(args, "window") || Has(args, "id") ? ResolveTarget(args) : DefaultDisplay();
        if (target.IsWindow)
        {
            var access = await EnsureAccessAsync(target.App, InputNeed.Pointer, AccessFlags.None, context, ct).ConfigureAwait(false);
            if (access is not null) return access;
        }
        var frames = Int(args, "frames", 4, 2, 8);
        var interval = Int(args, "interval_ms", 400, 50, 3000);
        var tiles = new List<Bitmap>();
        var offsets = new List<long>();
        var changes = new List<double>();
        var timer = Stopwatch.StartNew();
        byte[]? previous = null;
        try
        {
            for (var i = 0; i < frames; i++)
            {
                ct.ThrowIfCancellationRequested();
                using (var dpi = DpiScope.Enter())
                {
                    var frame = CurrentBounds(target);
                    using var captured = target.IsWindow
                        ? FrameCapture.CaptureWindow(target.Handle, frame, "auto", _settings.Current, context.SessionId)
                        : FrameCapture.CaptureScreen(frame, _settings.Current, context.SessionId);
                    offsets.Add(timer.ElapsedMilliseconds);
                    var signature = FrameCapture.Signature(captured.Bitmap);
                    if (previous is not null) changes.Add(Math.Round(FrameCapture.Compare(previous, signature, captured.Bitmap.Size).Ratio, 3));
                    previous = signature;
                    tiles.Add(FrameCapture.Resize(captured.Bitmap, FrameCapture.ScaleFor(captured.Bitmap.Size, 800)));
                }
                if (i + 1 < frames) await Task.Delay(interval, ct).ConfigureAwait(false);
            }
            using var strip = FrameCapture.Filmstrip(tiles, offsets, 1600);
            var encoded = FrameCapture.Encode(strip, 1, "jpeg", 70);
            var observed = Observe(target, context, ReadObserveOptions(args));
            var body = new
            {
                filmstrip = new { image_index = 0, frames, interval_ms = interval, offsets_ms = offsets, change_ratios = changes },
                state = observed.Body,
                note = "Image 0 is the timeline; image 1 is the current screenshot for this observation."
            };
            return new ToolReply(JsonSerializer.Serialize(body, WireJson.Options),
                Images: observed.Image is null ? [new WireImage(encoded.MimeType, encoded.Base64)] : [new WireImage(encoded.MimeType, encoded.Base64), observed.Image]);
        }
        finally
        {
            foreach (var tile in tiles) tile.Dispose();
        }
    }

    // ---- standalone wait / annotate ----

    private static async Task<ToolReply> WaitStandaloneAsync(JsonElement args, CancellationToken ct)
    {
        var ms = Int(args, "ms", 500, 0, 30000);
        await Task.Delay(ms, ct).ConfigureAwait(false);
        return Reply(new { waited_ms = ms });
    }

    private async Task<ToolReply> WaitForStandaloneAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
    {
        var target = Has(args, "display") || Has(args, "window") || Has(args, "id") ? ResolveTarget(args) : DefaultDisplay();
        if (target.IsWindow)
        {
            var access = await EnsureAccessAsync(target.App, InputNeed.Pointer, AccessFlags.None, context, ct).ConfigureAwait(false);
            if (access is not null) return access;
        }
        var outcome = await Task.Run(() => WaitFor(args, target, context, ct), ct).ConfigureAwait(false);
        var returnState = Str(args, "return_state") ?? "none";
        Observed? observed = null;
        if (returnState != "none" && (!target.IsWindow || DesktopWindows.IsValid(target.Handle)))
            observed = Observe(target, context, StateOptions(args, returnState));
        var body = JsonSerializer.Serialize(new { met = outcome.Met, waited_ms = outcome.WaitedMs, detail = outcome.Detail, state = observed?.Body },
            WireJson.Options);
        return new ToolReply(body, !outcome.Met, observed?.Image is null ? null : [observed.Image]);
    }

    private async Task<ToolReply> AnnotateStandaloneAsync(JsonElement args, AgentExecutionContext context, CancellationToken ct)
    {
        var target = Has(args, "display") || Has(args, "window") || Has(args, "id") ? ResolveTarget(args) : DefaultDisplay();
        if (target.IsWindow)
        {
            var access = await EnsureAccessAsync(target.App, InputNeed.Pointer, AccessFlags.None, context, ct).ConfigureAwait(false);
            if (access is not null) return access;
        }
        var observation = Has(args, "observation_id") ? PeekObservation(args, context, target, requireScreenshot: false) : null;
        return Reply(Annotate(args, target, observation, context));
    }

    internal static ObserveOptions StateOptions(JsonElement args, string returnState) => returnState switch
    {
        "accessibility" => ReadObserveOptions(args) with { Screenshot = false, Text = true },
        "screenshot" => ReadObserveOptions(args) with { Screenshot = true, Text = false },
        "full" => ReadObserveOptions(args) with { Screenshot = true, Text = true },
        _ => throw new ArgumentException("return_state must be none, accessibility, screenshot, or full.")
    };
}
