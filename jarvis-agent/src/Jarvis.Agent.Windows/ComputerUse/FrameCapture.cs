using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using JarvisCode.App.Services;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>A captured frame in physical screen pixels.</summary>
internal sealed class FrameImage(Bitmap bitmap, Rectangle frame, string backend, int masked) : IDisposable
{
    public Bitmap Bitmap { get; } = bitmap;
    public Rectangle Frame { get; } = frame;
    public string Backend { get; } = backend;
    public int Masked { get; } = masked;
    public void Dispose() => Bitmap.Dispose();
}

internal sealed record EncodedImage(string MimeType, string Base64, int Width, int Height, double Scale);

internal static class FrameCapture
{
    public const int SignatureWidth = 64, SignatureHeight = 48;
    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(codec => codec.MimeType == "image/jpeg");

    /// <summary>
    /// Captures a window. "auto" copies the screen when nothing from another process covers the window, which also
    /// shows its open menus, dropdowns and tooltips; otherwise PrintWindow renders it without changing focus.
    /// </summary>
    public static FrameImage CaptureWindow(nint handle, Rectangle frame, string mode, UiSettings settings, string? sessionId, bool mask = true)
    {
        using var dpi = DpiScope.Enter();
        if (mode == "screen" || (mode == "auto" && !DesktopWindows.IsOccluded(handle, frame)))
        {
            var screen = CopyScreen(frame);
            var masked = mask ? CaptureMask.Apply(screen, frame, settings, sessionId) : 0;
            return new FrameImage(screen, frame, "screen", masked);
        }
        var printed = PrintWindow(handle, frame);
        if (printed is not null) return new FrameImage(printed, frame, "print_window", 0);
        if (mode == "window") throw new InvalidOperationException("PrintWindow could not render this window. Use capture:\"screen\" or activate it.");
        var fallback = CopyScreen(frame);
        return new FrameImage(fallback, frame, "screen", mask ? CaptureMask.Apply(fallback, frame, settings, sessionId) : 0);
    }

    public static FrameImage CaptureScreen(Rectangle region, UiSettings settings, string? sessionId, bool mask = true)
    {
        using var dpi = DpiScope.Enter();
        var bitmap = CopyScreen(region);
        return new FrameImage(bitmap, region, "screen", mask ? CaptureMask.Apply(bitmap, region, settings, sessionId) : 0);
    }

    private static Bitmap CopyScreen(Rectangle region)
    {
        var bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(region.Location, Point.Empty, region.Size, CopyPixelOperation.SourceCopy);
        return bitmap;
    }

    private static Bitmap? PrintWindow(nint handle, Rectangle frame)
    {
        var raw = DesktopWindows.RawBounds(handle);
        using var full = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(full))
        {
            var hdc = graphics.GetHdc();
            bool printed;
            try { printed = CuNative.PrintWindow(handle, hdc, CuNative.PwRenderFullContent); }
            finally { graphics.ReleaseHdc(hdc); }
            if (!printed) return null;
        }
        var crop = new Rectangle(frame.Left - raw.Left, frame.Top - raw.Top, frame.Width, frame.Height);
        crop.Intersect(new Rectangle(Point.Empty, full.Size));
        if (crop.Width <= 0 || crop.Height <= 0) return null;
        var result = full.Clone(crop, PixelFormat.Format32bppArgb);
        if (IsBlank(result))
        {
            result.Dispose();
            return null;
        }
        return result;
    }

    internal static bool IsBlank(Bitmap bitmap)
    {
        var samples = 0;
        var blank = 0;
        for (var y = 1; y <= 7; y++)
        for (var x = 1; x <= 7; x++)
        {
            var argb = bitmap.GetPixel(bitmap.Width * x / 8, bitmap.Height * y / 8).ToArgb();
            samples++;
            if (argb is 0 or -16777216) blank++;
        }
        return blank == samples;
    }

    public static double ScaleFor(Size frame, int maxImageSize)
    {
        var longest = Math.Max(frame.Width, frame.Height);
        return longest <= maxImageSize ? 1.0 : maxImageSize / (double)longest;
    }

    public static Bitmap Resize(Bitmap source, double scale)
    {
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var target = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(target);
        graphics.InterpolationMode = scale < 0.75 ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = CompositingQuality.HighSpeed;
        graphics.DrawImage(source, new Rectangle(0, 0, width, height));
        return target;
    }

    public static EncodedImage Encode(Bitmap image, double scale, string format, int quality)
    {
        using var output = new MemoryStream();
        if (format == "png")
        {
            image.Save(output, ImageFormat.Png);
            return new("image/png", Convert.ToBase64String(output.ToArray()), image.Width, image.Height, scale);
        }
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 30, 95));
        image.Save(output, Jpeg, parameters);
        return new("image/jpeg", Convert.ToBase64String(output.ToArray()), image.Width, image.Height, scale);
    }

    /// <summary>A coarse grayscale thumbnail used to detect whether an action changed the screen.</summary>
    public static byte[] Signature(Bitmap source)
    {
        using var thumb = new Bitmap(SignatureWidth, SignatureHeight, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(thumb))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            graphics.DrawImage(source, new Rectangle(0, 0, SignatureWidth, SignatureHeight));
        }
        var data = thumb.LockBits(new Rectangle(0, 0, SignatureWidth, SignatureHeight), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[data.Stride];
            var result = new byte[SignatureWidth * SignatureHeight];
            for (var y = 0; y < SignatureHeight; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, data.Stride);
                for (var x = 0; x < SignatureWidth; x++)
                    result[y * SignatureWidth + x] = (byte)((row[x * 3] * 29 + row[x * 3 + 1] * 150 + row[x * 3 + 2] * 77) >> 8);
            }
            return result;
        }
        finally { thumb.UnlockBits(data); }
    }

    /// <summary>Fraction of signature cells that changed and their bounding box in image pixels.</summary>
    public static (double Ratio, int Cells, Rectangle? Region) Compare(byte[] before, byte[] after, Size image, int threshold = 6)
    {
        if (before.Length != after.Length) return (1, before.Length, new Rectangle(Point.Empty, image));
        int changed = 0, minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var i = 0; i < before.Length; i++)
        {
            if (Math.Abs(before[i] - after[i]) <= threshold) continue;
            changed++;
            var x = i % SignatureWidth;
            var y = i / SignatureWidth;
            minX = Math.Min(minX, x); minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
        }
        if (changed == 0) return (0, 0, null);
        var left = minX * image.Width / SignatureWidth;
        var top = minY * image.Height / SignatureHeight;
        var right = (maxX + 1) * image.Width / SignatureWidth;
        var bottom = (maxY + 1) * image.Height / SignatureHeight;
        return (changed / (double)before.Length, changed, Rectangle.FromLTRB(left, top, right, bottom));
    }

    private static readonly Color[] MarkColors =
    [
        Color.FromArgb(230, 236, 72, 153), Color.FromArgb(230, 59, 130, 246), Color.FromArgb(230, 16, 185, 129),
        Color.FromArgb(230, 245, 158, 11), Color.FromArgb(230, 139, 92, 246), Color.FromArgb(230, 239, 68, 68)
    ];

    /// <summary>Set-of-Marks: numbered boxes that let the model refer to elements by index instead of pixels.</summary>
    public static void DrawMarks(Bitmap image, IEnumerable<(int Index, Rectangle Bounds)> marks)
    {
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.None;
        graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel);
        foreach (var (index, bounds) in marks)
        {
            var color = MarkColors[index % MarkColors.Length];
            using var pen = new Pen(color, 1.5f);
            graphics.DrawRectangle(pen, bounds);
            var label = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var size = graphics.MeasureString(label, font);
            var box = new RectangleF(bounds.Left, Math.Max(0, bounds.Top - size.Height + 1), size.Width + 2, size.Height - 1);
            using var fill = new SolidBrush(color);
            graphics.FillRectangle(fill, box);
            graphics.DrawString(label, font, Brushes.White, box.Left + 1, box.Top - 1);
        }
    }

    /// <summary>
    /// A thin red crosshair where the last pointer action landed, with a gap so the exact pixel stays visible; lets the
    /// model see whether a click hit what it meant to.
    /// </summary>
    public static void DrawPointer(Bitmap image, Point at)
    {
        if (at.X < 0 || at.Y < 0 || at.X >= image.Width || at.Y >= image.Height) return;
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.None;
        using var halo = new Pen(Color.FromArgb(200, 255, 255, 255), 3);
        using var line = new Pen(Color.FromArgb(240, 239, 68, 68), 1);
        const int gap = 3, arm = 8;
        foreach (var pen in new[] { halo, line })
        {
            graphics.DrawLine(pen, at.X - gap - arm, at.Y, at.X - gap, at.Y);
            graphics.DrawLine(pen, at.X + gap, at.Y, at.X + gap + arm, at.Y);
            graphics.DrawLine(pen, at.X, at.Y - gap - arm, at.X, at.Y - gap);
            graphics.DrawLine(pen, at.X, at.Y + gap, at.X, at.Y + gap + arm);
        }
    }

    /// <summary>Tiles frames captured over time into one image so the model can see what happened between them.</summary>
    public static Bitmap Filmstrip(IReadOnlyList<Bitmap> frames, IReadOnlyList<long> offsets, int maxWidth)
    {
        var columns = frames.Count <= 3 ? frames.Count : (int)Math.Ceiling(Math.Sqrt(frames.Count));
        var rows = (int)Math.Ceiling(frames.Count / (double)columns);
        var tileWidth = Math.Max(160, maxWidth / columns);
        var tileHeight = Math.Max(90, (int)(tileWidth * frames[0].Height / (double)frames[0].Width));
        var strip = new Bitmap(tileWidth * columns, tileHeight * rows, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(strip);
        graphics.Clear(Color.FromArgb(20, 20, 28));
        graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        using var font = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var label = new SolidBrush(Color.FromArgb(220, 15, 23, 42));
        for (var i = 0; i < frames.Count; i++)
        {
            var x = i % columns * tileWidth;
            var y = i / columns * tileHeight;
            graphics.DrawImage(frames[i], new Rectangle(x + 1, y + 1, tileWidth - 2, tileHeight - 2));
            var text = $"#{i + 1} +{offsets[i]}ms";
            var size = graphics.MeasureString(text, font);
            graphics.FillRectangle(label, x + 4, y + 4, size.Width + 6, size.Height + 2);
            graphics.DrawString(text, font, Brushes.White, x + 7, y + 5);
        }
        return strip;
    }
}

/// <summary>
/// Paints over windows of denied or (when grants are required) ungranted applications in a screen copy, matching the
/// baseline masking rules while leaving Jarvis' own click-through overlays (excluded from capture) untouched.
/// </summary>
internal static class CaptureMask
{
    /// <summary>
    /// Password managers and the Windows credential prompt. Their windows are always masked and never targeted, whatever
    /// the grants say: what they show is exactly what must never reach a model.
    /// </summary>
    private static readonly HashSet<string> SecretApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "1password", "bitwarden", "keepass", "keepassxc", "dashlane", "lastpass", "protonpass", "enpass", "roboform", "nordpass",
        "keeper", "keeperpasswordmanager", "credentialuibroker"
    };

    public static bool IsSecretApp(string app) =>
        SecretApps.Contains(Path.GetFileNameWithoutExtension(app).Replace(" ", "", StringComparison.Ordinal));

    /// <summary>A secret app's window, or Control Panel's Credential Manager (an Explorer window).</summary>
    public static bool IsSecretWindow(nint handle, string app) =>
        IsSecretApp(app) || (app.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
            DesktopWindows.Title(handle).Contains("Credential Manager", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when a screenshot shows this application unmasked.</summary>
    public static bool Shows(UiSettings settings, string? sessionId, string app) =>
        !IsSecretApp(app) && !ComputerUseAppPolicy.IsDenied(settings, app) &&
        (!settings.RequireComputerUseGrants || ComputerUseGrants.GrantedTier(settings, sessionId, app) is not null);

    /// <summary>Jarvis' own overlay; click-through windows of other processes are masked like any other window.</summary>
    internal static bool IsOwnOverlay(nint handle)
    {
        var ex = (long)CuNative.GetWindowLongPtr(handle, CuNative.GwlExStyle);
        return (ex & CuNative.WsExLayered) != 0 && (ex & CuNative.WsExTransparent) != 0 &&
            DesktopWindows.ProcessId(handle) == (uint)Environment.ProcessId;
    }

    public static int Apply(Bitmap capture, Rectangle region, UiSettings settings, string? sessionId)
    {
        var windows = new List<(nint Handle, Rectangle Bounds, bool Mask)>();
        CuNative.EnumWindows((handle, _) =>
        {
            if (!CuNative.IsWindowVisible(handle) || CuNative.IsIconic(handle) || DesktopWindows.IsCloaked(handle)) return true;
            if (IsOwnOverlay(handle)) return true;
            if (DesktopWindows.ClassName(handle) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow") return true;
            try
            {
                var bounds = DesktopWindows.VisibleBounds(handle);
                if (bounds.Width <= 0 || bounds.Height <= 0 || !bounds.IntersectsWith(region)) return true;
                string? app;
                try { app = DesktopWindows.AppFor(handle); }
                catch (ArgumentException) { app = null; }
                windows.Add((handle, bounds, app is not null && (!Shows(settings, sessionId, app) || IsSecretWindow(handle, app))));
            }
            catch (InvalidOperationException) { }
            return true;
        }, 0);
        // Most captures mask nothing; only then is the copy of the frame needed.
        if (!windows.Any(window => window.Mask)) return 0;
        using var original = (Bitmap)capture.Clone();
        using var graphics = Graphics.FromImage(capture);
        using var mask = new SolidBrush(Color.FromArgb(60, 60, 66));
        using var visibleMask = new Region(Rectangle.Empty);
        var maskedRects = new List<Rectangle>();
        for (var i = windows.Count - 1; i >= 0; i--)
        {
            var (_, bounds, masked) = windows[i];
            bounds.Intersect(region);
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            var target = new Rectangle(bounds.X - region.X, bounds.Y - region.Y, bounds.Width, bounds.Height);
            if (masked)
            {
                graphics.FillRectangle(mask, target);
                visibleMask.Union(target);
                maskedRects.Add(target);
            }
            else
            {
                graphics.DrawImage(original, target, target, GraphicsUnit.Pixel);
                visibleMask.Exclude(target);
            }
        }
        return maskedRects.Count(rect => visibleMask.IsVisible(rect));
    }
}
