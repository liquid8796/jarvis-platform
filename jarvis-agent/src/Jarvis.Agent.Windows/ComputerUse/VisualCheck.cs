using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>
/// A grayscale copy of a captured frame at reduced resolution. Used to verify that the area under a coordinate still
/// looks like the screenshot the model planned on, to measure what an action changed near the pointer and to leave out
/// unchanged screenshots. Frames are only ever compared with frames from the same capture backend: a screen copy and a
/// PrintWindow rendering of the same window differ (menus, Mica, DWM effects) even when nothing changed.
/// </summary>
internal sealed class GrayFrame
{
    public const int MaxSide = 1280;
    /// <summary>Gray levels two pixels must differ by to count as changed (about ΣΔRGB &gt; 84).</summary>
    public const int PixelDelta = 28;

    public GrayFrame(byte[] pixels, Size size, Rectangle frame, string backend)
    {
        if (pixels.Length != size.Width * size.Height) throw new ArgumentException("Pixel count does not match the size.");
        Pixels = pixels;
        Size = size;
        Frame = frame;
        Backend = backend;
    }

    public byte[] Pixels { get; }
    public Size Size { get; }
    /// <summary>Screen rectangle (physical pixels) the frame covers.</summary>
    public Rectangle Frame { get; }
    public string Backend { get; }

    public static GrayFrame From(FrameImage captured) => From(captured.Bitmap, captured.Frame, captured.Backend);

    public static GrayFrame From(Bitmap source, Rectangle frame, string backend)
    {
        var scale = Math.Min(1.0, MaxSide / (double)Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var small = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(small))
        {
            graphics.InterpolationMode = scale < 1 ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(source, new Rectangle(0, 0, width, height));
        }
        var data = small.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[data.Stride];
            var pixels = new byte[width * height];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, data.Stride);
                for (var x = 0; x < width; x++)
                    pixels[y * width + x] = (byte)((row[x * 3] * 29 + row[x * 3 + 1] * 150 + row[x * 3 + 2] * 77) >> 8);
            }
            return new GrayFrame(pixels, new Size(width, height), frame, backend);
        }
        finally { small.UnlockBits(data); }
    }

    /// <summary>True when both frames cover the same screen area at the same size and come from the same backend.</summary>
    public bool Comparable(GrayFrame other) => other.Frame == Frame && other.Size == Size && other.Backend == Backend;

    /// <summary>
    /// Pixels inside <paramref name="screen"/> (physical pixels, clipped to the frame) whose gray level differs by more than
    /// <paramref name="delta"/>, the number compared, and the bounding box of the changed pixels in frame pixels.
    /// </summary>
    public static (int Changed, int Total, Rectangle Box) Diff(GrayFrame before, GrayFrame after, Rectangle? screen = null, int delta = PixelDelta)
    {
        if (!before.Comparable(after)) throw new ArgumentException("Frames from different areas, sizes or capture backends cannot be compared.");
        var area = screen is { } region ? before.ToPixels(region) : new Rectangle(Point.Empty, before.Size);
        area.Intersect(new Rectangle(Point.Empty, before.Size));
        if (area.Width <= 0 || area.Height <= 0) return (0, 0, Rectangle.Empty);
        int changed = 0, minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        var width = before.Size.Width;
        for (var y = area.Top; y < area.Bottom; y++)
        {
            var offset = y * width;
            for (var x = area.Left; x < area.Right; x++)
            {
                if (Math.Abs(before.Pixels[offset + x] - after.Pixels[offset + x]) <= delta) continue;
                changed++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        return (changed, area.Width * area.Height, changed == 0 ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1));
    }

    /// <summary>
    /// A change too small to matter: nothing, or one thin vertical streak (a blinking text caret, at most 4 physical
    /// pixels wide and 48 tall). Anything else, even a small checkbox tick, counts as a change.
    /// </summary>
    public bool IsCaretOnly((int Changed, int Total, Rectangle Box) diff)
    {
        if (diff.Changed == 0) return true;
        var sx = Size.Width / (double)Frame.Width;
        var sy = Size.Height / (double)Frame.Height;
        return diff.Box.Width <= Math.Max(1, (int)Math.Ceiling(4 * sx)) && diff.Box.Height <= Math.Max(2, (int)Math.Ceiling(48 * sy));
    }

    /// <summary>True when the changed share of the compared pixels exceeds what caret blinks and anti-aliasing produce.</summary>
    public static bool Significant((int Changed, int Total, Rectangle Box) diff) =>
        diff.Total > 0 && diff.Changed > Math.Max(4, diff.Total * 0.008);

    /// <summary>Maps a screen rectangle to frame pixels (rounded outward).</summary>
    public Rectangle ToPixels(Rectangle screen)
    {
        var sx = Size.Width / (double)Frame.Width;
        var sy = Size.Height / (double)Frame.Height;
        return Rectangle.FromLTRB(
            (int)Math.Floor((screen.Left - Frame.Left) * sx), (int)Math.Floor((screen.Top - Frame.Top) * sy),
            (int)Math.Ceiling((screen.Right - Frame.Left) * sx), (int)Math.Ceiling((screen.Bottom - Frame.Top) * sy));
    }

    /// <summary>
    /// The screen area that identifies what is under <paramref name="point"/>: the hit-tested element's bounds when they are
    /// a reasonable size (so a neighbour's hover or pressed state does not count), otherwise a small box around the point.
    /// <paramref name="dpi"/> is the display scale (1.0 at 96 DPI).
    /// </summary>
    public static Rectangle TargetPatch(Point point, Rectangle? element, double dpi)
    {
        dpi = Math.Clamp(dpi, 0.5, 4);
        var box = new Rectangle(point.X - (int)(60 * dpi), point.Y - (int)(22 * dpi), (int)(120 * dpi), (int)(44 * dpi));
        if (element is { Width: > 0, Height: > 0 } bounds && bounds.Contains(point) &&
            bounds.Width <= 420 * dpi && bounds.Height <= 140 * dpi)
            box = bounds;
        var minimum = (int)(24 * dpi);
        if (box.Width < minimum) box = new Rectangle(point.X - minimum / 2, box.Top, minimum, box.Height);
        if (box.Height < minimum) box = new Rectangle(box.Left, point.Y - minimum / 2, box.Width, minimum);
        return box;
    }
}

/// <summary>
/// Recent screenshots by screenshot_id, kept apart from the observation store so their pixels outlive the observation
/// for a short while (unchanged-screenshot checks) while memory stays bounded.
/// </summary>
internal sealed class FrameLedger(int capacity = 16)
{
    internal sealed record Entry(string Scope, nint Key, GrayFrame Gray, double Scale, long Ticks);

    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public void Put(string screenshotId, string scope, nint key, GrayFrame gray, double scale)
    {
        lock (_sync)
        {
            _entries[screenshotId] = new Entry(scope, key, gray, scale, Environment.TickCount64);
            _order.Enqueue(screenshotId);
            while (_entries.Count > capacity && _order.TryDequeue(out var old)) _entries.Remove(old);
            while (_order.Count > capacity * 4 && _order.TryDequeue(out _)) { }
        }
    }

    /// <summary>The frame of a screenshot this session took of this target within the last 10 minutes, or null.</summary>
    public Entry? Get(string? screenshotId, string scope, nint key)
    {
        if (string.IsNullOrEmpty(screenshotId)) return null;
        lock (_sync)
        {
            return _entries.TryGetValue(screenshotId, out var entry) && entry.Scope == scope && entry.Key == key &&
                   Environment.TickCount64 - entry.Ticks < 600_000 ? entry : null;
        }
    }
}
