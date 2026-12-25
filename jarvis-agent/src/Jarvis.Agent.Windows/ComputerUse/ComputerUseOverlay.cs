using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>One on-screen annotation in physical screen pixels.</summary>
internal sealed record OverlayShape(string Kind, Rectangle Box, Point[] Points, string? Text, Color Color, int Thickness)
{
    public Color? TextColor { get; init; }
    public Color? Background { get; init; }
    public float FontSize { get; init; } = 16;
}

/// <summary>Skydive-style collaboration layer: annotations, action markers and an interruptible review countdown.</summary>
internal interface IComputerUseOverlay : IDisposable
{
    bool Available { get; }
    void Show(string scope, IReadOnlyList<OverlayShape> shapes, int durationMs, bool replace);
    void Clear(string? scope);
    void Flash(Point at, string? caption);
    /// <summary>Shows a countdown before a sensitive action. Returns false when the user cancelled it.</summary>
    bool Review(string message, Rectangle anchor, int durationMs, IUserInputScope input, CancellationToken ct);
}

internal sealed class NullComputerUseOverlay : IComputerUseOverlay
{
    public static readonly NullComputerUseOverlay Instance = new();
    public bool Available => false;
    public void Show(string scope, IReadOnlyList<OverlayShape> shapes, int durationMs, bool replace) { }
    public void Clear(string? scope) { }
    public void Flash(Point at, string? caption) { }
    public bool Review(string message, Rectangle anchor, int durationMs, IUserInputScope input, CancellationToken ct) => true;
    public void Dispose() { }
}

/// <summary>
/// A per-pixel-alpha, click-through, never-activated topmost window owned by a dedicated message-loop thread.
/// It is excluded from screen capture, so the model's screenshots never contain Jarvis' own drawings.
/// </summary>
internal sealed class LayeredComputerUseOverlay(Func<nint, bool>? isProtectedWindow = null) : IComputerUseOverlay
{
    private const string ClassName = "JarvisComputerUseOverlay";
    private const uint WmProcess = CuNative.WmApp + 7;
    // The window class lives for the process, so its procedure must never be collected.
    private static readonly CuNative.WndProc WindowProcedure = (hwnd, message, wParam, lParam) => CuNative.DefWindowProc(hwnd, message, wParam, lParam);
    private static int _classRegistered;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly List<Item> _items = [];
    private readonly object _startSync = new();
    private Thread? _thread;
    private uint _threadId;
    private nint _hwnd;
    private bool _visible;
    private bool _failed;
    private Timer? _ticker;
    private bool _ticking;
    private int _disposed;

    private sealed record Item(string Scope, OverlayShape Shape, long Expires, long Created);

    public bool Available
    {
        get
        {
            EnsureStarted();
            return _hwnd != 0 && !_failed;
        }
    }

    public void Show(string scope, IReadOnlyList<OverlayShape> shapes, int durationMs, bool replace)
    {
        var now = Environment.TickCount64;
        var expires = durationMs <= 0 ? long.MaxValue : now + durationMs;
        Post(() =>
        {
            if (replace) _items.RemoveAll(item => item.Scope == scope);
            foreach (var shape in shapes) _items.Add(new Item(scope, shape, expires, now));
            Render();
        });
    }

    public void Clear(string? scope)
    {
        if (_thread is null) return;
        Post(() =>
        {
            _items.RemoveAll(item => scope is null || item.Scope == scope);
            Render();
        });
    }

    public void Flash(Point at, string? caption)
    {
        var now = Environment.TickCount64;
        Post(() =>
        {
            _items.Add(new Item("~flash", new OverlayShape("pulse", new Rectangle(at.X - 18, at.Y - 18, 36, 36), [at], caption,
                Color.FromArgb(235, 56, 189, 248), 3), now + 650, now));
            Render();
        });
    }

    public bool Review(string message, Rectangle anchor, int durationMs, IUserInputScope input, CancellationToken ct)
    {
        if (!Available) return true;
        var now = Environment.TickCount64;
        var id = "~review-" + Guid.NewGuid().ToString("N");
        var banner = new OverlayShape("review", anchor, [], message, Color.FromArgb(240, 251, 146, 60), 3);
        Post(() =>
        {
            _items.Add(new Item(id, banner, now + durationMs + 500, now));
            Render();
        });
        try { return !input.WaitForUserInput(durationMs, ct); }
        finally { Clear(id); }
    }

    private void Post(Action action)
    {
        if (Volatile.Read(ref _disposed) == 1) return;
        EnsureStarted();
        if (_failed || _threadId == 0) return;
        _work.Enqueue(action);
        CuNative.PostThreadMessage(_threadId, WmProcess, 0, 0);
    }

    private void EnsureStarted()
    {
        if (_thread is not null || _failed) return;
        lock (_startSync)
        {
            if (_thread is not null || _failed) return;
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Jarvis computer_use overlay" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            if (!ready.Wait(TimeSpan.FromSeconds(3))) _failed = true;
        }
    }

    private void Run(ManualResetEventSlim ready)
    {
        try
        {
            _ = CuNative.SetThreadDpiAwarenessContext(CuNative.DpiAwarenessPerMonitorV2);
            _threadId = CuNative.GetCurrentThreadId();
            var module = CuNative.GetModuleHandle(null);
            if (Interlocked.Exchange(ref _classRegistered, 1) == 0)
            {
                var windowClass = new CuNative.WndClassEx
                {
                    Size = (uint)Marshal.SizeOf<CuNative.WndClassEx>(),
                    WndProc = Marshal.GetFunctionPointerForDelegate(WindowProcedure),
                    Instance = module,
                    ClassName = ClassName
                };
                _ = CuNative.RegisterClassEx(ref windowClass);
            }
            var exStyle = CuNative.WsExLayered | CuNative.WsExTransparent | CuNative.WsExTopmost | CuNative.WsExToolWindow | CuNative.WsExNoActivate;
            _hwnd = CuNative.CreateWindowEx((uint)exStyle, ClassName, "", CuNative.WsPopup, 0, 0, 1, 1, 0, 0, module, 0);
            if (_hwnd == 0) _failed = true;
            else _ = CuNative.SetWindowDisplayAffinity(_hwnd, CuNative.WdaExcludeFromCapture);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            _failed = true;
        }
        finally { ready.Set(); }
        if (_failed) return;
        _ticker = new Timer(_ => Post(Render), null, Timeout.Infinite, Timeout.Infinite);
        while (CuNative.GetMessage(out var message, 0, 0, 0) > 0)
        {
            if (message.Message == WmProcess)
            {
                while (_work.TryDequeue(out var work))
                {
                    try { work(); }
                    catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException) { }
                }
                continue;
            }
            CuNative.TranslateMessage(ref message);
            CuNative.DispatchMessage(ref message);
        }
        CuNative.DestroyWindow(_hwnd);
        _hwnd = 0;
    }

    private void Render()
    {
        var now = Environment.TickCount64;
        _items.RemoveAll(item => item.Expires <= now);
        var animate = _items.Any(item => item.Expires != long.MaxValue);
        if (animate != _ticking)
        {
            _ticking = animate;
            _ticker?.Change(animate ? 100 : Timeout.Infinite, animate ? 100 : Timeout.Infinite);
        }
        var (jarvisWindowShown, shields) = Shields();
        // Model annotations disappear while a Jarvis window (an approval or access prompt) is up, so nothing can point
        // at or relabel it; Jarvis' own status, flashes and review banners ("~" scopes) stay but are clipped.
        var shown = jarvisWindowShown ? _items.Where(item => item.Scope.StartsWith('~')).ToList() : _items;
        if (shown.Count == 0)
        {
            if (_visible) CuNative.ShowWindow(_hwnd, CuNative.SwHide);
            _visible = false;
            return;
        }
        var bounds = Rectangle.Empty;
        foreach (var item in shown)
        {
            var box = Extent(item.Shape);
            bounds = bounds.IsEmpty ? box : Rectangle.Union(bounds, box);
        }
        bounds.Intersect(System.Windows.Forms.SystemInformation.VirtualScreen);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var bitmap = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.Clear(Color.Transparent);
            graphics.TranslateTransform(-bounds.Left, -bounds.Top);
            foreach (var shield in shields) graphics.ExcludeClip(shield);
            foreach (var item in shown) Draw(graphics, item, now);
        }
        Present(bitmap, bounds);
    }

    /// <summary>
    /// Screen areas the overlay must never cover: Jarvis' own windows and windows of denied applications. Re-evaluated
    /// on every frame (10 per second while anything is shown), so a prompt that opens later is still protected.
    /// </summary>
    private (bool JarvisWindowShown, List<Rectangle> Areas) Shields()
    {
        var own = (uint)Environment.ProcessId;
        var areas = new List<Rectangle>();
        var jarvisWindowShown = false;
        CuNative.EnumWindows((handle, _) =>
        {
            if (handle == _hwnd || !CuNative.IsWindowVisible(handle) || CuNative.IsIconic(handle) || DesktopWindows.IsCloaked(handle)) return true;
            var mine = DesktopWindows.ProcessId(handle) == own;
            if (mine ? CaptureMask.IsOwnOverlay(handle) : isProtectedWindow?.Invoke(handle) != true) return true;
            try
            {
                var area = DesktopWindows.VisibleBounds(handle);
                if (area.Width <= 0 || area.Height <= 0) return true;
                areas.Add(area);
                jarvisWindowShown |= mine;
            }
            catch (InvalidOperationException) { }
            return true;
        }, 0);
        return (jarvisWindowShown, areas);
    }

    private static Rectangle Extent(OverlayShape shape)
    {
        var box = shape.Box;
        foreach (var point in shape.Points)
            box = box.IsEmpty ? new Rectangle(point, new Size(1, 1)) : Rectangle.Union(box, new Rectangle(point, new Size(1, 1)));
        var scale = Scale(box.Location);
        var pad = (int)((24 + shape.Thickness * 3) * scale);
        var wide = shape.Text is null ? 0 : (int)(470 * scale);
        var tall = shape.Text is null ? 0 : (int)(140 * scale);
        return Rectangle.FromLTRB(box.Left - pad, box.Top - pad - tall, box.Right + pad + wide, box.Bottom + pad + tall);
    }

    private static float Scale(Point at)
    {
        var monitor = CuNative.MonitorFromPoint(new CuNative.Point { X = at.X, Y = at.Y }, 2);
        try { return CuNative.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96f : 1f; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return 1f; }
    }

    private static void Draw(Graphics graphics, Item item, long now)
    {
        var shape = item.Shape;
        var anchor = shape.Box.IsEmpty && shape.Points.Length > 0 ? shape.Points[0] : new Point(shape.Box.Left, shape.Box.Top);
        var scale = Scale(anchor);
        var thickness = Math.Max(1f, shape.Thickness * scale);
        using var glow = new Pen(Color.FromArgb(70, shape.Color), thickness * 3.2f) { LineJoin = LineJoin.Round };
        using var pen = new Pen(shape.Color, thickness) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (shape.Kind)
        {
            case "circle":
                graphics.DrawEllipse(glow, shape.Box);
                graphics.DrawEllipse(pen, shape.Box);
                break;
            case "rect":
                using (var path = Rounded(shape.Box, 8 * scale))
                {
                    graphics.DrawPath(glow, path);
                    graphics.DrawPath(pen, path);
                }
                break;
            case "arrow" when shape.Points.Length >= 2:
                pen.CustomEndCap = new AdjustableArrowCap(4.5f, 5.5f, true);
                graphics.DrawLine(glow, shape.Points[0], shape.Points[1]);
                graphics.DrawLine(pen, shape.Points[0], shape.Points[1]);
                break;
            case "path" when shape.Points.Length >= 2:
                graphics.DrawLines(glow, shape.Points);
                graphics.DrawLines(pen, shape.Points);
                break;
            case "point":
            case "pulse":
                var center = shape.Points.Length > 0 ? shape.Points[0] : new Point(shape.Box.Left + shape.Box.Width / 2, shape.Box.Top + shape.Box.Height / 2);
                var age = Math.Clamp((now - item.Created) / 650f, 0f, 1f);
                var radius = (shape.Kind == "pulse" ? 10 + 16 * age : 12) * scale;
                using (var fill = new SolidBrush(Color.FromArgb(shape.Kind == "pulse" ? (int)(160 * (1 - age)) : 200, shape.Color)))
                    graphics.FillEllipse(fill, center.X - 5 * scale, center.Y - 5 * scale, 10 * scale, 10 * scale);
                graphics.DrawEllipse(pen, center.X - radius, center.Y - radius, radius * 2, radius * 2);
                break;
            case "review":
                using (var path = Rounded(shape.Box, 8 * scale))
                {
                    graphics.DrawPath(glow, path);
                    graphics.DrawPath(pen, path);
                }
                var total = Math.Max(1, item.Expires - 500 - item.Created);
                var remaining = Math.Clamp(1f - (now - item.Created) / (float)total, 0f, 1f);
                DrawNote(graphics, shape with { Background = Color.FromArgb(235, 30, 27, 46) }, new Point(shape.Box.Left, shape.Box.Top), scale, remaining);
                return;
        }
        if (shape.Text is { Length: > 0 } && shape.Kind != "text")
            DrawNote(graphics, shape, shape.Kind is "point" or "pulse" && shape.Points.Length > 0
                ? new Point(shape.Points[0].X + (int)(18 * scale), shape.Points[0].Y - (int)(12 * scale))
                : new Point(shape.Box.Left, shape.Box.Top), scale, null);
        else if (shape.Kind == "text")
            DrawNote(graphics, shape, shape.Points.Length > 0 ? shape.Points[0] : new Point(shape.Box.Left, shape.Box.Top), scale, null, below: true);
    }

    private static void DrawNote(Graphics graphics, OverlayShape shape, Point anchor, float scale, float? progress, bool below = false)
    {
        using var font = new Font("Segoe UI", shape.FontSize * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        var text = shape.Text ?? "";
        var size = graphics.MeasureString(text, font, (int)(400 * scale));
        var padding = 8 * scale;
        var top = below ? anchor.Y : anchor.Y - size.Height - padding * 2 - 6 * scale;
        var box = new RectangleF(anchor.X, top, size.Width + padding * 2, size.Height + padding * 2 + (progress is null ? 0 : 6 * scale));
        using (var path = Rounded(Rectangle.Round(box), 7 * scale))
        using (var background = new SolidBrush(shape.Background ?? Color.FromArgb(225, 24, 24, 38)))
        using (var border = new Pen(Color.FromArgb(200, shape.Color), Math.Max(1f, 1.5f * scale)))
        {
            graphics.FillPath(background, path);
            graphics.DrawPath(border, path);
        }
        using (var brush = new SolidBrush(shape.TextColor ?? Color.White))
            graphics.DrawString(text, font, brush, new RectangleF(box.X + padding, box.Y + padding, size.Width + 2, size.Height + 2));
        if (progress is { } value)
        {
            using var bar = new SolidBrush(shape.Color);
            graphics.FillRectangle(bar, box.X + padding, box.Bottom - padding - 2 * scale, (box.Width - padding * 2) * value, 3 * scale);
        }
    }

    private static GraphicsPath Rounded(Rectangle box, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Max(2f, Math.Min(radius * 2, Math.Min(box.Width, box.Height)));
        path.AddArc(box.Left, box.Top, diameter, diameter, 180, 90);
        path.AddArc(box.Right - diameter, box.Top, diameter, diameter, 270, 90);
        path.AddArc(box.Right - diameter, box.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(box.Left, box.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void Present(Bitmap bitmap, Rectangle bounds)
    {
        var screen = CuNative.GetDC(0);
        var memory = CuNative.CreateCompatibleDC(screen);
        var hbitmap = bitmap.GetHbitmap(Color.FromArgb(0));
        var previous = CuNative.SelectObject(memory, hbitmap);
        try
        {
            var size = new CuNative.Size { Cx = bounds.Width, Cy = bounds.Height };
            var source = new CuNative.Point();
            var destination = new CuNative.Point { X = bounds.Left, Y = bounds.Top };
            var blend = new CuNative.BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            CuNative.UpdateLayeredWindow(_hwnd, screen, ref destination, ref size, memory, ref source, 0, ref blend, 2);
            CuNative.SetWindowPos(_hwnd, -1, 0, 0, 0, 0, CuNative.SwpNoMove | CuNative.SwpNoSize | CuNative.SwpNoActivate);
            if (!_visible) CuNative.ShowWindow(_hwnd, CuNative.SwShowNoActivate);
            _visible = true;
        }
        finally
        {
            CuNative.SelectObject(memory, previous);
            CuNative.DeleteObject(hbitmap);
            CuNative.DeleteDC(memory);
            CuNative.ReleaseDC(0, screen);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _ticker?.Dispose();
        if (_threadId != 0) CuNative.PostThreadMessage(_threadId, CuNative.WmQuit, 0, 0);
        _thread?.Join(TimeSpan.FromSeconds(2));
    }
}
