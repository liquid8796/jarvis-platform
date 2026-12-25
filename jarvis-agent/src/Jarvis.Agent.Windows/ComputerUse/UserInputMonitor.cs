using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Jarvis.Agent.Windows.ComputerUse;

internal enum UserInterrupt { None, UserActive, EmergencyStop }

/// <summary>Detects a person taking control while Jarvis is driving the desktop.</summary>
internal interface IUserInputMonitor
{
    /// <summary>Raised when the user presses Esc twice within one second while monitoring is active.</summary>
    event Action? EmergencyStop;
    IUserInputScope Begin();
}

internal interface IUserInputScope : IDisposable
{
    bool HooksActive { get; }
    UserInterrupt Check();
    /// <summary>Like <see cref="Check"/>, but a lone Escape waits out the double-press window before it counts as a takeover.</summary>
    UserInterrupt Settle(CancellationToken ct);
    /// <summary>Waits up to <paramref name="milliseconds"/>; true as soon as the user provides physical input.</summary>
    bool WaitForUserInput(int milliseconds, CancellationToken ct);
}

/// <summary>
/// Low-level mouse/keyboard hooks, installed while Jarvis drives the desktop and kept for a short linger period between
/// calls so Esc twice also stops an agent that is still thinking. Events Jarvis injects carry
/// <see cref="DesktopInput.Tag"/> and are ignored, as are injected placeholder keys that other software (including UI
/// Automation itself) sends as no-op keystrokes; any other movement, click, wheel or key press means the user is
/// taking over. The hooks only record timestamps; keystrokes are never stored.
/// </summary>
internal sealed class UserInputMonitor(int lingerMs = 30000) : IUserInputMonitor, IDisposable
{
    private const int WhKeyboardLl = 13, WhMouseLl = 14;
    private const uint LlmhfInjected = 0x01, LlkhfInjected = 0x10, LlkhfUp = 0x80;
    private const int WmMouseMove = 0x0200;
    private const int DoublePressMs = 1000;
    private readonly object _sync = new();
    private HookThread? _thread;
    private Timer? _linger;
    private int _scopes;
    private bool _disposed;

    public event Action? EmergencyStop;

    public IUserInputScope Begin()
    {
        HookThread thread;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _linger?.Dispose();
            _linger = null;
            _thread ??= HookThread.Start(() => ThreadPool.QueueUserWorkItem(_ => EmergencyStop?.Invoke()));
            _scopes++;
            thread = _thread;
        }
        return new Scope(this, thread, thread.Generation());
    }

    private void End()
    {
        lock (_sync)
        {
            if (--_scopes > 0 || _thread is null || _disposed) return;
            _linger?.Dispose();
            _linger = new Timer(_ => StopIfIdle(), null, lingerMs, Timeout.Infinite);
        }
    }

    private void StopIfIdle()
    {
        HookThread? stop;
        lock (_sync)
        {
            if (_scopes > 0) return;
            stop = _thread;
            _thread = null;
            _linger?.Dispose();
            _linger = null;
        }
        stop?.Stop();
    }

    public void Dispose()
    {
        HookThread? stop;
        lock (_sync)
        {
            _disposed = true;
            _linger?.Dispose();
            _linger = null;
            stop = _thread;
            _thread = null;
        }
        stop?.Stop();
    }

    private sealed class Scope(UserInputMonitor owner, HookThread thread, long since) : IUserInputScope
    {
        private int _disposed;
        public bool HooksActive => thread.Active;
        public UserInterrupt Check() => thread.Interrupt(since);

        public UserInterrupt Settle(CancellationToken ct)
        {
            var state = Check();
            while (state == UserInterrupt.UserActive && thread.EscapePendingMs() is > 0 and var remaining)
            {
                if (ct.WaitHandle.WaitOne(Math.Min(remaining, 25))) break;
                state = Check();
            }
            return state;
        }

        public bool WaitForUserInput(int milliseconds, CancellationToken ct)
        {
            var deadline = Environment.TickCount64 + milliseconds;
            while (Environment.TickCount64 < deadline)
            {
                if (Check() != UserInterrupt.None) return true;
                if (ct.WaitHandle.WaitOne(25)) ct.ThrowIfCancellationRequested();
            }
            return Check() != UserInterrupt.None;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.End();
        }
    }

    private sealed class HookThread
    {
        private readonly ManualResetEventSlim _ready = new();
        private readonly CuNative.HookProc _mouse;
        private readonly CuNative.HookProc _keyboard;
        private readonly Action _emergency;
        private nint _mouseHook, _keyboardHook;
        private uint _threadId;
        private volatile bool _stopRequested;
        private long _sequence;
        private long _userActivity = -1;
        private long _emergencySequence = -1;
        private long _lastEscape;
        private bool _escapeDown;
        private volatile bool _escapeIsLatest;
        private Point? _lastPoint;
        private long _lastPhysicalMove;
        private double _travel;

        private HookThread(Action emergency)
        {
            _emergency = emergency;
            _mouse = MouseHook;
            _keyboard = KeyboardHook;
        }

        public bool Active => _mouseHook != 0 && _keyboardHook != 0;

        public static HookThread Start(Action emergency)
        {
            var hook = new HookThread(emergency);
            var thread = new Thread(hook.Run) { IsBackground = true, Name = "Jarvis computer_use input monitor" };
            thread.Start();
            hook._ready.Wait(TimeSpan.FromSeconds(5));
            return hook;
        }

        /// <summary>A marker; activity recorded after it belongs to the caller's scope.</summary>
        public long Generation() => Interlocked.Increment(ref _sequence);

        public UserInterrupt Interrupt(long since)
        {
            if (Interlocked.Read(ref _emergencySequence) > since) return UserInterrupt.EmergencyStop;
            return Interlocked.Read(ref _userActivity) > since ? UserInterrupt.UserActive : UserInterrupt.None;
        }

        /// <summary>Milliseconds left in the double-press window when the latest physical input was a lone Escape.</summary>
        public int EscapePendingMs()
        {
            if (!_escapeIsLatest) return 0;
            var age = Environment.TickCount64 - Interlocked.Read(ref _lastEscape);
            return age < DoublePressMs ? (int)(DoublePressMs - age) : 0;
        }

        public void Stop()
        {
            _stopRequested = true;
            if (_threadId != 0) CuNative.PostThreadMessage(_threadId, CuNative.WmQuit, 0, 0);
        }

        private void Run()
        {
            _threadId = CuNative.GetCurrentThreadId();
            using (DpiScope.Enter())
                if (CuNative.GetCursorPos(out var cursor)) _lastPoint = new Point(cursor.X, cursor.Y);
            // Windows silently removes a low-level hook whose callback is too slow, so compile the callbacks up front.
            foreach (var name in new[] { nameof(MouseHook), nameof(KeyboardHook), nameof(MarkUser), nameof(IsPlaceholderKey) })
                RuntimeHelpers.PrepareMethod(typeof(HookThread).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)!.MethodHandle);
            RuntimeHelpers.PrepareMethod(typeof(DesktopInput).GetMethod(nameof(DesktopInput.IsOwn))!.MethodHandle);
            _ = DesktopInput.LastProgrammaticCursor;
            var module = CuNative.GetModuleHandle(null);
            _mouseHook = CuNative.SetWindowsHookEx(WhMouseLl, _mouse, module, 0);
            _keyboardHook = CuNative.SetWindowsHookEx(WhKeyboardLl, _keyboard, module, 0);
            _ready.Set();
            try
            {
                while (!_stopRequested && CuNative.GetMessage(out var message, 0, 0, 0) > 0)
                {
                    CuNative.TranslateMessage(ref message);
                    CuNative.DispatchMessage(ref message);
                }
            }
            finally
            {
                if (_mouseHook != 0) CuNative.UnhookWindowsHookEx(_mouseHook);
                if (_keyboardHook != 0) CuNative.UnhookWindowsHookEx(_keyboardHook);
                _mouseHook = _keyboardHook = 0;
            }
        }

        private void MarkUser(bool escape)
        {
            _escapeIsLatest = escape;
            Interlocked.Exchange(ref _userActivity, Interlocked.Increment(ref _sequence));
        }

        private nint MouseHook(int code, nint wParam, nint lParam)
        {
            if (code >= 0)
            {
                // MSLLHOOKSTRUCT: pt.x 0, pt.y 4, mouseData 8, flags 12, time 16, dwExtraInfo 24 (x64).
                var flags = (uint)Marshal.ReadInt32(lParam, 12);
                var own = (flags & LlmhfInjected) != 0 && DesktopInput.IsOwn((nuint)Marshal.ReadIntPtr(lParam, 24));
                var point = new Point(Marshal.ReadInt32(lParam, 0), Marshal.ReadInt32(lParam, 4));
                if (!own)
                {
                    if ((int)wParam == WmMouseMove)
                    {
                        var mark = DesktopInput.LastProgrammaticCursor;
                        var programmatic = mark is not null && Environment.TickCount64 - mark.Ticks < 300 &&
                            Math.Abs(mark.Point.X - point.X) <= 1 && Math.Abs(mark.Point.Y - point.Y) <= 1;
                        if (!programmatic)
                        {
                            var now = Environment.TickCount64;
                            if (now - _lastPhysicalMove > 500) _travel = 0;
                            _lastPhysicalMove = now;
                            if (_lastPoint is { } last) _travel += Math.Abs(point.X - last.X) + Math.Abs(point.Y - last.Y);
                            if (_travel > 6)
                            {
                                _travel = 0;
                                MarkUser(false);
                            }
                        }
                    }
                    else MarkUser(false);
                }
                _lastPoint = point;
            }
            return CuNative.CallNextHookEx(0, code, wParam, lParam);
        }

        private nint KeyboardHook(int code, nint wParam, nint lParam)
        {
            if (code >= 0)
            {
                // KBDLLHOOKSTRUCT: vkCode 0, scanCode 4, flags 8, time 12, dwExtraInfo 16 (x64).
                var flags = (uint)Marshal.ReadInt32(lParam, 8);
                var vk = Marshal.ReadInt32(lParam, 0);
                var injected = (flags & LlkhfInjected) != 0;
                var own = injected && DesktopInput.IsOwn((nuint)Marshal.ReadIntPtr(lParam, 16));
                if (!own && !(injected && IsPlaceholderKey(vk)))
                {
                    var up = (flags & LlkhfUp) != 0;
                    if (vk == 0x1B)
                    {
                        if (up) _escapeDown = false;
                        else if (!_escapeDown)
                        {
                            _escapeDown = true;
                            var now = Environment.TickCount64;
                            var previous = Interlocked.Exchange(ref _lastEscape, now);
                            if (_escapeIsLatest && now - previous <= DoublePressMs)
                            {
                                Interlocked.Exchange(ref _emergencySequence, Interlocked.Increment(ref _sequence));
                                _emergency();
                            }
                            MarkUser(escape: true);
                        }
                    }
                    else if (!up) MarkUser(escape: false);
                }
            }
            return CuNative.CallNextHookEx(0, code, wParam, lParam);
        }

        /// <summary>
        /// Reserved or unassigned virtual keys. Software injects them as no-op keystrokes (UI Automation sends one to
        /// obtain foreground rights before a pattern call activates a background window; AutoHotkey and PowerToys mask
        /// menus with them), so an injected one is never a person typing and must not interrupt a run.
        /// </summary>
        private static bool IsPlaceholderKey(int vk) =>
            vk is 0x07 or 0x0A or 0x0B or 0x0E or 0x0F or >= 0x3A and <= 0x40 or 0x5E or >= 0x88 and <= 0x8F or
                >= 0x97 and <= 0x9F or 0xB8 or 0xB9 or >= 0xC1 and <= 0xDA or 0xE0 or 0xE8 or 0xFC or 0xFF;
    }
}
/// <summary>Monitor used when hooks are unwanted (tests, headless hosts).</summary>
internal sealed class NullUserInputMonitor : IUserInputMonitor
{
    public static readonly NullUserInputMonitor Instance = new();
    public event Action? EmergencyStop { add { } remove { } }
    public IUserInputScope Begin() => new Scope();

    private sealed class Scope : IUserInputScope
    {
        public bool HooksActive => false;
        public UserInterrupt Check() => UserInterrupt.None;
        public UserInterrupt Settle(CancellationToken ct) => UserInterrupt.None;
        public bool WaitForUserInput(int milliseconds, CancellationToken ct)
        {
            if (ct.WaitHandle.WaitOne(milliseconds)) ct.ThrowIfCancellationRequested();
            return false;
        }
        public void Dispose() { }
    }
}
