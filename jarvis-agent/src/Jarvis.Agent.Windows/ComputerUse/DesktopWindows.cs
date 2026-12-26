using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>Per-thread PerMonitorV2 DPI context so window, cursor and capture coordinates are physical pixels.</summary>
internal readonly struct DpiScope : IDisposable
{
    private readonly nint _previous;
    private DpiScope(nint previous) => _previous = previous;

    public static DpiScope Enter()
    {
        try { return new DpiScope(CuNative.SetThreadDpiAwarenessContext(CuNative.DpiAwarenessPerMonitorV2)); }
        catch (EntryPointNotFoundException) { return default; }
    }

    public void Dispose()
    {
        if (_previous != 0)
            try { CuNative.SetThreadDpiAwarenessContext(_previous); } catch (EntryPointNotFoundException) { }
    }
}

internal sealed record DesktopWindow(nint Handle, string App, uint ProcessId, string Title, Rectangle Bounds,
    bool Minimized, bool Maximized, bool Foreground, int ZOrder);

/// <summary>Top-level window discovery, identity, activation and occlusion checks.</summary>
internal static class DesktopWindows
{
    private static readonly object NameSync = new();
    private static readonly Dictionary<uint, (string Name, long Ticks)> Names = [];
    private static readonly Dictionary<uint, (int? Level, long Ticks)> Integrity = [];
    private static int? _ownIntegrity;

    public static void EnsureProcessDpiAwareness()
    {
        try { _ = CuNative.SetProcessDpiAwarenessContext(CuNative.DpiAwarenessPerMonitorV2); }
        catch (EntryPointNotFoundException) { }
    }

    /// <summary>Visible, uncloaked top-level windows in z-order (topmost first).</summary>
    public static IReadOnlyList<DesktopWindow> Enumerate(bool requireTitle = true)
    {
        using var dpi = DpiScope.Enter();
        var handles = new List<nint>();
        CuNative.EnumWindows((handle, _) => { handles.Add(handle); return true; }, 0);
        var foreground = CuNative.GetForegroundWindow();
        var result = new List<DesktopWindow>();
        var z = 0;
        foreach (var handle in handles)
        {
            if (!CuNative.IsWindowVisible(handle) || IsCloaked(handle)) continue;
            if (requireTitle && CuNative.GetWindowTextLength(handle) == 0) continue;
            var window = TryDescribe(handle, foreground, z);
            if (window is null || window.Bounds.Width <= 0 || window.Bounds.Height <= 0) continue;
            result.Add(window);
            z++;
        }
        return result;
    }

    public static DesktopWindow Describe(nint handle)
    {
        using var dpi = DpiScope.Enter();
        return TryDescribe(handle, CuNative.GetForegroundWindow(), -1)
            ?? throw new ArgumentException("Window handle is no longer valid. Call list_windows again.");
    }

    private static DesktopWindow? TryDescribe(nint handle, nint foreground, int z)
    {
        try
        {
            var pid = ProcessId(handle);
            return new DesktopWindow(handle, AppName(pid), pid, Title(handle), VisibleBounds(handle),
                CuNative.IsIconic(handle), CuNative.IsZoomed(handle), handle == foreground, z);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    public static bool IsValid(nint handle) => handle != 0 && CuNative.IsWindow(handle) && CuNative.IsWindowVisible(handle);

    public static bool IsCloaked(nint handle) =>
        CuNative.DwmGetWindowAttribute(handle, CuNative.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    /// <summary>Window bounds without the invisible resize borders Windows 10+ adds around top-level windows.</summary>
    public static Rectangle VisibleBounds(nint handle)
    {
        using var dpi = DpiScope.Enter();
        if (!CuNative.IsIconic(handle) &&
            CuNative.DwmGetWindowAttribute(handle, CuNative.DwmwaExtendedFrameBounds, out CuNative.Rect frame, Marshal.SizeOf<CuNative.Rect>()) == 0 &&
            frame.Right > frame.Left && frame.Bottom > frame.Top)
            return Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
        return RawBounds(handle);
    }

    public static Rectangle RawBounds(nint handle)
    {
        using var dpi = DpiScope.Enter();
        if (!CuNative.GetWindowRect(handle, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            throw new InvalidOperationException("Window bounds are unavailable.");
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    public static string Title(nint handle)
    {
        var length = Math.Clamp(CuNative.GetWindowTextLength(handle), 0, 4096);
        if (length == 0) return "";
        var text = new StringBuilder(length + 1);
        _ = CuNative.GetWindowText(handle, text, text.Capacity);
        return text.ToString();
    }

    public static string ClassName(nint handle)
    {
        var text = new StringBuilder(256);
        _ = CuNative.GetClassName(handle, text, text.Capacity);
        return text.ToString();
    }

    public static uint ProcessId(nint handle)
    {
        _ = CuNative.GetWindowThreadProcessId(handle, out var pid);
        return pid;
    }

    public static string AppName(uint pid)
    {
        var now = Environment.TickCount64;
        lock (NameSync)
            if (Names.TryGetValue(pid, out var cached) && now - cached.Ticks < 5000) return cached.Name;
        string name;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new ArgumentException("Window handle is no longer valid. Call list_windows again.");
        }
        lock (NameSync)
        {
            if (Names.Count > 512) Names.Clear();
            Names[pid] = (name, now);
        }
        return name;
    }

    public static string AppFor(nint handle) => AppName(ProcessId(handle));

    public static bool MatchesApp(string actual, string requested) =>
        actual.Equals(requested, StringComparison.OrdinalIgnoreCase) ||
        Path.GetFileNameWithoutExtension(actual).Equals(Path.GetFileNameWithoutExtension(requested), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the foreground window is the target or another window of the same process (dialog, menu, popup).</summary>
    public static bool ForegroundBelongsTo(nint target)
    {
        var foreground = CuNative.GetForegroundWindow();
        if (foreground == 0) return false;
        if (foreground == target) return true;
        return ProcessId(foreground) == ProcessId(target);
    }

    /// <summary>The window with keyboard focus (or the caret) on the thread that owns <paramref name="window"/>; 0 if none.</summary>
    public static nint FocusedChild(nint window)
    {
        if (window == 0) return 0;
        var info = new CuNative.GuiThreadInfo { Size = Marshal.SizeOf<CuNative.GuiThreadInfo>() };
        var thread = CuNative.GetWindowThreadProcessId(window, out _);
        if (thread == 0 || !CuNative.GetGUIThreadInfo(thread, ref info)) return 0;
        return info.Focus != 0 ? info.Focus : info.Caret;
    }

    /// <summary>Waits until the thread of <paramref name="window"/> has handled its queue (true), or false if it is hung.</summary>
    public static bool WaitForIdle(nint window, uint timeoutMs = 2000) =>
        window != 0 && CuNative.SendMessageTimeout(window, 0x0000, 0, 0, CuNative.SmtoAbortIfHung, timeoutMs, out _) != 0;

    /// <summary>True when the pointer shows the busy or working-in-background cursor (an app is still loading).</summary>
    public static bool CursorBusy()
    {
        var info = new CuNative.CursorInfo { Size = Marshal.SizeOf<CuNative.CursorInfo>() };
        if (!CuNative.GetCursorInfo(ref info) || info.Cursor == 0) return false;
        return info.Cursor == CuNative.LoadCursor(0, 32514) || info.Cursor == CuNative.LoadCursor(0, 32650);
    }

    /// <summary>Display scale at a screen point (1.0 at 96 DPI).</summary>
    public static double DpiScale(Point at)
    {
        var monitor = CuNative.MonitorFromPoint(new CuNative.Point { X = at.X, Y = at.Y }, 2);
        try { return CuNative.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96d : 1d; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return 1d; }
    }

    /// <summary>
    /// Activates a window without relying on the Agent already being foreground. Windows refuses plain
    /// SetForegroundWindow from background processes; thread-input attachment and an injected placeholder-key
    /// unlock are tried before reporting failure.
    /// </summary>
    public static bool Activate(nint handle, int timeoutMs = 700)
    {
        using var dpi = DpiScope.Enter();
        if (CuNative.IsIconic(handle)) CuNative.ShowWindow(handle, CuNative.SwRestore);
        if (ForegroundOwnedBy(handle)) return true;
        if (CuNative.SetForegroundWindow(handle) && WaitForeground(handle, 120)) return true;

        var foreground = CuNative.GetForegroundWindow();
        var foregroundThread = foreground == 0 ? 0 : CuNative.GetWindowThreadProcessId(foreground, out _);
        var current = CuNative.GetCurrentThreadId();
        if (foregroundThread != 0 && foregroundThread != current && CuNative.AttachThreadInput(current, foregroundThread, true))
        {
            try
            {
                CuNative.BringWindowToTop(handle);
                CuNative.SetForegroundWindow(handle);
            }
            finally { CuNative.AttachThreadInput(current, foregroundThread, false); }
            if (WaitForeground(handle, 120)) return true;
        }

        DesktopInput.TapForForegroundUnlock();
        CuNative.SetForegroundWindow(handle);
        return WaitForeground(handle, Math.Max(150, timeoutMs - 240));
    }

    private static bool ForegroundOwnedBy(nint handle)
    {
        var foreground = CuNative.GetForegroundWindow();
        if (foreground == handle) return true;
        if (foreground == 0 || ProcessId(foreground) != ProcessId(handle)) return false;
        // A modal dialog or menu owned by the target already has focus; re-activating the owner would be refused.
        for (var owner = CuNative.GetWindow(foreground, CuNative.GwOwner); owner != 0; owner = CuNative.GetWindow(owner, CuNative.GwOwner))
            if (owner == handle) return true;
        return false;
    }

    private static bool WaitForeground(nint handle, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        do
        {
            if (ForegroundOwnedBy(handle)) return true;
            Thread.Sleep(15);
        } while (Environment.TickCount64 < deadline);
        return ForegroundOwnedBy(handle);
    }

    /// <summary>
    /// Dialogs and popups that belong to the target: windows it owns (directly or through an owner chain) and
    /// unowned popup-style windows of the same process (menus, dropdowns) above it that overlap its frame.
    /// Other top-level windows of a multi-window process are not included.
    /// </summary>
    public static IReadOnlyList<nint> RelatedPopups(nint target, Rectangle frame, int max = 8)
    {
        using var dpi = DpiScope.Enter();
        var pid = ProcessId(target);
        var near = Rectangle.Inflate(frame, 400, 400);
        var result = new List<nint>();
        CuNative.EnumWindows((handle, _) =>
        {
            if (handle == target) return false;
            if (!CuNative.IsWindowVisible(handle) || IsCloaked(handle) || ProcessId(handle) != pid) return true;
            var owned = false;
            for (var owner = CuNative.GetWindow(handle, CuNative.GwOwner); owner != 0; owner = CuNative.GetWindow(owner, CuNative.GwOwner))
                if (owner == target) { owned = true; break; }
            var popup = ((long)CuNative.GetWindowLongPtr(handle, CuNative.GwlStyle) & CuNative.WsPopup) != 0 &&
                CuNative.GetWindow(handle, CuNative.GwOwner) == 0;
            if (owned || popup)
            {
                try
                {
                    if (RawBounds(handle).IntersectsWith(near)) result.Add(handle);
                }
                catch (InvalidOperationException) { }
            }
            return result.Count < max;
        }, 0);
        return result;
    }

    /// <summary>
    /// True when a visible window from another process lies above the target and overlaps the frame. Only Jarvis' own
    /// click-through overlay (excluded from capture) is ignored; another process' click-through window still covers
    /// the target in a screen copy.
    /// </summary>
    public static bool IsOccluded(nint target, Rectangle frame)
    {
        using var dpi = DpiScope.Enter();
        var pid = ProcessId(target);
        var occluded = false;
        var reachedTarget = false;
        CuNative.EnumWindows((handle, _) =>
        {
            if (handle == target) { reachedTarget = true; return false; }
            if (!CuNative.IsWindowVisible(handle) || IsCloaked(handle)) return true;
            if (CaptureMask.IsOwnOverlay(handle)) return true;
            if (ProcessId(handle) == pid) return true;
            try
            {
                var bounds = VisibleBounds(handle);
                if (bounds.IntersectsWith(frame)) { occluded = true; return false; }
            }
            catch (InvalidOperationException) { }
            return true;
        }, 0);
        return occluded || !reachedTarget;
    }

    /// <summary>The top-level window under a screen point, for target verification before pointer input.</summary>
    public static nint RootAt(Point screen)
    {
        using var dpi = DpiScope.Enter();
        var handle = CuNative.WindowFromPoint(new CuNative.Point { X = screen.X, Y = screen.Y });
        if (handle == 0) return 0;
        var root = CuNative.GetAncestor(handle, CuNative.GaRoot);
        return root == 0 ? handle : root;
    }

    /// <summary>True when the target process runs at a higher integrity level, where Windows UIPI drops our input.</summary>
    public static bool IsHigherIntegrity(uint pid)
    {
        var own = _ownIntegrity ??= IntegrityLevel((uint)Environment.ProcessId);
        var target = CachedIntegrity(pid);
        return own is not null && target is not null && target > own;
    }

    private static int? CachedIntegrity(uint pid)
    {
        var now = Environment.TickCount64;
        lock (NameSync)
            if (Integrity.TryGetValue(pid, out var cached) && now - cached.Ticks < 30000) return cached.Level;
        var level = IntegrityLevel(pid);
        lock (NameSync)
        {
            if (Integrity.Count > 256) Integrity.Clear();
            Integrity[pid] = (level, now);
        }
        return level;
    }

    private static int? IntegrityLevel(uint pid)
    {
        const uint queryLimited = 0x1000, tokenQuery = 0x0008;
        const int tokenIntegrityLevel = 25;
        var process = CuNative.OpenProcess(queryLimited, false, pid);
        if (process == 0) return null;
        try
        {
            if (!CuNative.OpenProcessToken(process, tokenQuery, out var token)) return null;
            try
            {
                CuNative.GetTokenInformation(token, tokenIntegrityLevel, 0, 0, out var length);
                if (length <= 0 || length > 4096) return null;
                var buffer = Marshal.AllocHGlobal(length);
                try
                {
                    if (!CuNative.GetTokenInformation(token, tokenIntegrityLevel, buffer, length, out _)) return null;
                    var sid = Marshal.ReadIntPtr(buffer);
                    var count = Marshal.ReadByte(CuNative.GetSidSubAuthorityCount(sid));
                    return count == 0 ? null : Marshal.ReadInt32(CuNative.GetSidSubAuthority(sid, (uint)(count - 1)));
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { CuNative.CloseHandle(token); }
        }
        finally { CuNative.CloseHandle(process); }
    }
}
