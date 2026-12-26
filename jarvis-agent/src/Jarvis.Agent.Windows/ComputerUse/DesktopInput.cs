using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace Jarvis.Agent.Windows.ComputerUse;

internal enum MouseButton { Left, Right, Middle }

/// <summary>Pointer/keyboard pacing. Fast keeps tool calls short; slower profiles let a person follow along.</summary>
internal sealed record SpeedProfile(string Name, int GlideMs, int TypeDelayMs, int StepDelayMs, int SettleMs)
{
    public static readonly SpeedProfile Fast = new("fast", 0, 0, 35, 25);
    public static readonly SpeedProfile Balanced = new("balanced", 140, 6, 120, 40);
    public static readonly SpeedProfile Deliberate = new("deliberate", 380, 28, 320, 80);

    public static SpeedProfile Parse(string? value) => value switch
    {
        null or "" or "fast" => Fast,
        "balanced" => Balanced,
        "deliberate" => Deliberate,
        _ => throw new ArgumentException("speed must be fast, balanced, or deliberate.")
    };
}

internal readonly record struct KeySpec(ushort Vk, bool Extended);

/// <summary>Parses chords such as "ctrl+shift+t", "alt+F4", "ctrl++", "?" and xdotool/DOM key names.</summary>
internal static class KeyChord
{
    private static readonly HashSet<ushort> ExtendedKeys =
    [
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90, 0xA3, 0xA5,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3
    ];

    public static readonly HashSet<ushort> ModifierKeys = [0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5];

    private static readonly Dictionary<string, ushort> Names = new(StringComparer.Ordinal)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["lctrl"] = 0xA2, ["controll"] = 0xA2, ["rctrl"] = 0xA3, ["controlr"] = 0xA3,
        ["alt"] = 0x12, ["option"] = 0x12, ["lalt"] = 0xA4, ["altl"] = 0xA4, ["ralt"] = 0xA5, ["altr"] = 0xA5, ["altgr"] = 0xA5,
        ["shift"] = 0x10, ["lshift"] = 0xA0, ["shiftl"] = 0xA0, ["rshift"] = 0xA1, ["shiftr"] = 0xA1,
        ["win"] = 0x5B, ["windows"] = 0x5B, ["super"] = 0x5B, ["meta"] = 0x5B, ["cmd"] = 0x5B, ["command"] = 0x5B,
        ["lwin"] = 0x5B, ["superl"] = 0x5B, ["metal"] = 0x5B, ["rwin"] = 0x5C, ["superr"] = 0x5C, ["metar"] = 0x5C,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["esc"] = 0x1B, ["escape"] = 0x1B, ["space"] = 0x20, ["spacebar"] = 0x20,
        ["backspace"] = 0x08, ["back"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["prior"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22, ["next"] = 0x22,
        ["up"] = 0x26, ["arrowup"] = 0x26, ["down"] = 0x28, ["arrowdown"] = 0x28, ["left"] = 0x25, ["arrowleft"] = 0x25, ["right"] = 0x27, ["arrowright"] = 0x27,
        ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91, ["pause"] = 0x13, ["break"] = 0x13,
        ["printscreen"] = 0x2C, ["print"] = 0x2C, ["prtsc"] = 0x2C, ["snapshot"] = 0x2C,
        ["apps"] = 0x5D, ["menu"] = 0x5D, ["contextmenu"] = 0x5D,
        ["multiply"] = 0x6A, ["kpmultiply"] = 0x6A, ["add"] = 0x6B, ["kpadd"] = 0x6B, ["separator"] = 0x6C,
        ["subtract"] = 0x6D, ["kpsubtract"] = 0x6D, ["decimal"] = 0x6E, ["kpdecimal"] = 0x6E, ["divide"] = 0x6F, ["kpdivide"] = 0x6F,
        ["plus"] = 0xBB, ["equal"] = 0xBB, ["equals"] = 0xBB, ["minus"] = 0xBD, ["hyphen"] = 0xBD, ["dash"] = 0xBD,
        ["comma"] = 0xBC, ["period"] = 0xBE, ["dot"] = 0xBE, ["slash"] = 0xBF, ["backslash"] = 0xDC, ["semicolon"] = 0xBA,
        ["quote"] = 0xDE, ["apostrophe"] = 0xDE, ["backquote"] = 0xC0, ["grave"] = 0xC0, ["backtick"] = 0xC0, ["tilde"] = 0xC0,
        ["bracketleft"] = 0xDB, ["lbracket"] = 0xDB, ["bracketright"] = 0xDD, ["rbracket"] = 0xDD,
        ["volumemute"] = 0xAD, ["volumedown"] = 0xAE, ["volumeup"] = 0xAF, ["medianext"] = 0xB0, ["mediaprev"] = 0xB1,
        ["mediaprevious"] = 0xB1, ["mediastop"] = 0xB2, ["mediaplaypause"] = 0xB3, ["browserback"] = 0xA6,
        ["browserforward"] = 0xA7, ["browserrefresh"] = 0xA8, ["browserhome"] = 0xAC
    };

    /// <summary>Returns null on success; otherwise a model-readable error.</summary>
    public static string? Parse(string chord, out List<KeySpec> keys)
    {
        keys = [];
        if (string.IsNullOrEmpty(chord)) return "Empty key chord.";
        if (chord.Length > 64) return "Key chord is too long.";
        foreach (var token in Tokens(chord))
        {
            if (Resolve(token, keys) is { } error) return error;
        }
        if (keys.Count == 0) return "Empty key chord.";
        if (keys.Count > 8) return "A chord may contain at most 8 keys.";
        return null;
    }

    /// <summary>
    /// The chord in one spelling ("ctrl+alt+delete", "meta+l", "shift+delete") whatever aliases the caller used
    /// ("lwin+l", "lalt+f4", "control+return"), so grant and review checks cannot be sidestepped by a synonym.
    /// </summary>
    public static string Canonical(IReadOnlyList<KeySpec> keys)
    {
        var modifiers = new SortedSet<int>();
        var others = new List<string>();
        foreach (var key in keys)
        {
            switch (key.Vk)
            {
                case 0x11 or 0xA2 or 0xA3: modifiers.Add(0); break;
                case 0x12 or 0xA4 or 0xA5: modifiers.Add(1); break;
                case 0x10 or 0xA0 or 0xA1: modifiers.Add(2); break;
                case 0x5B or 0x5C: modifiers.Add(3); break;
                default: others.Add(KeyName(key.Vk)); break;
            }
        }
        string[] names = ["ctrl", "alt", "shift", "meta"];
        return string.Join('+', modifiers.Select(index => names[index]).Concat(others));
    }

    private static string KeyName(ushort vk) => vk switch
    {
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => char.ToLowerInvariant((char)vk).ToString(),
        >= 0x70 and <= 0x87 => "f" + (vk - 0x6F).ToString(System.Globalization.CultureInfo.InvariantCulture),
        0x0D => "enter", 0x09 => "tab", 0x1B => "escape", 0x20 => "space", 0x08 => "backspace", 0x2E => "delete",
        0x2D => "insert", 0x24 => "home", 0x23 => "end", 0x21 => "pageup", 0x22 => "pagedown", 0x25 => "left",
        0x26 => "up", 0x27 => "right", 0x28 => "down", 0x5D => "apps", 0x2C => "printscreen",
        _ => "vk" + vk.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)
    };

    private static IEnumerable<string> Tokens(string chord)
    {
        if (chord == "+") { yield return "+"; yield break; }
        var current = new System.Text.StringBuilder();
        for (var i = 0; i < chord.Length; i++)
        {
            var c = chord[i];
            if (c == '+' && current.Length > 0)
            {
                yield return current.ToString();
                current.Clear();
            }
            else if (c == '+' && (i == chord.Length - 1 || chord[i + 1] == '+'))
            {
                yield return "+";
                if (i + 1 < chord.Length) i++;
            }
            else if (c != '+') current.Append(c);
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static string? Resolve(string raw, List<KeySpec> keys)
    {
        var token = raw.Trim();
        if (token.Length == 0) token = raw;
        if (token.Length == 1)
        {
            var c = token[0];
            if (char.IsAsciiLetterOrDigit(c)) { keys.Add(new((ushort)char.ToUpperInvariant(c), false)); return null; }
            if (c == ' ') { keys.Add(new(0x20, false)); return null; }
            var scan = CuNative.VkKeyScanEx(c, CuNative.GetKeyboardLayout(0));
            if (scan == -1) return $"Key '{token}' is not on the active keyboard layout. Use type_text for characters.";
            var shifts = (scan >> 8) & 0xFF;
            if ((shifts & 1) != 0) keys.Add(new(0x10, false));
            if ((shifts & 2) != 0) keys.Add(new(0x11, false));
            if ((shifts & 4) != 0) keys.Add(new(0x12, false));
            keys.Add(new((ushort)(scan & 0xFF), false));
            return null;
        }
        var name = token.ToLowerInvariant().Replace("_", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (name is "kpenter" or "numpadenter") { keys.Add(new(0x0D, true)); return null; }
        if (Names.TryGetValue(name, out var vk)) { keys.Add(new(vk, ExtendedKeys.Contains(vk))); return null; }
        if (name.Length is >= 2 and <= 3 && name[0] == 'f' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 24)
        { keys.Add(new((ushort)(0x70 + f - 1), false)); return null; }
        foreach (var prefix in new[] { "numpad", "kp" })
            if (name.StartsWith(prefix, StringComparison.Ordinal) && name.Length == prefix.Length + 1 && char.IsAsciiDigit(name[^1]))
            { keys.Add(new((ushort)(0x60 + (name[^1] - '0')), false)); return null; }
        return $"Unknown key '{token}'. Use names like enter, tab, escape, backspace, delete, up, pagedown, home, f5, ctrl, alt, shift, win, or a single character.";
    }
}

/// <summary>
/// SendInput driver. Every event carries <see cref="Tag"/> in dwExtraInfo so the user-input monitor can tell
/// Jarvis' own injected input from a person taking control.
/// </summary>
internal static class DesktopInput
{
    public static readonly nint Tag = 0x4A525653;
    private const uint InputMouse = 0, InputKeyboard = 1;
    private const uint MouseMove = 0x0001, LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;
    private const uint MiddleDown = 0x0020, MiddleUp = 0x0040, Wheel = 0x0800, HWheel = 0x1000, Absolute = 0x8000, VirtualDesk = 0x4000;
    private const uint KeyExtended = 0x0001, KeyUp = 0x0002, KeyUnicode = 0x0004;
    private static readonly object HeldSync = new();
    private static readonly HashSet<KeySpec> HeldKeys = [];
    private static readonly HashSet<MouseButton> HeldButtons = [];
    private static CursorMark? _programmaticCursor;

    internal sealed record CursorMark(Point Point, long Ticks);

    public static bool IsOwn(nuint extraInfo) => extraInfo == (nuint)Tag;

    /// <summary>The last cursor position Jarvis set directly (SetCursorPos is not tagged like SendInput).</summary>
    public static CursorMark? LastProgrammaticCursor => Volatile.Read(ref _programmaticCursor);

    public static Point CursorPosition()
    {
        using var dpi = DpiScope.Enter();
        return CuNative.GetCursorPos(out var point) ? new Point(point.X, point.Y) : Point.Empty;
    }

    public static void MoveTo(Point target, SpeedProfile speed, CancellationToken ct)
    {
        using var dpi = DpiScope.Enter();
        if (speed.GlideMs > 0)
        {
            var start = CursorPosition();
            var distance = Math.Sqrt(Math.Pow(target.X - start.X, 2) + Math.Pow(target.Y - start.Y, 2));
            var duration = (int)Math.Clamp(speed.GlideMs * Math.Min(1.0, 0.35 + distance / 900.0), 0, speed.GlideMs);
            var steps = Math.Max(1, duration / 8);
            for (var i = 1; i < steps; i++)
            {
                ct.ThrowIfCancellationRequested();
                var t = (double)i / steps;
                var eased = 1 - Math.Pow(1 - t, 3);
                Send(MouseEvent(new Point((int)Math.Round(start.X + (target.X - start.X) * eased),
                    (int)Math.Round(start.Y + (target.Y - start.Y) * eased)), MouseMove));
                Thread.Sleep(8);
            }
        }
        Send(MouseEvent(target, MouseMove));
        if (CuNative.GetCursorPos(out var actual) && (actual.X != target.X || actual.Y != target.Y))
        {
            Volatile.Write(ref _programmaticCursor, new CursorMark(target, Environment.TickCount64));
            CuNative.SetCursorPos(target.X, target.Y);
        }
    }

    public static void Click(Point screen, MouseButton button, int count, IReadOnlyList<KeySpec> modifiers, SpeedProfile speed, CancellationToken ct)
    {
        using var dpi = DpiScope.Enter();
        MoveTo(screen, speed, ct);
        Thread.Sleep(speed.SettleMs);
        PressKeys(modifiers);
        try
        {
            var (down, up) = Flags(button);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                Send(MouseEvent(screen, down), MouseEvent(screen, up));
                if (i + 1 < count) Thread.Sleep(45);
            }
        }
        finally { ReleaseKeys(modifiers); }
    }

    public static void ButtonDown(MouseButton button)
    {
        using var dpi = DpiScope.Enter();
        Send(MouseEvent(CursorPosition(), Flags(button).Down));
        lock (HeldSync) HeldButtons.Add(button);
    }

    public static void ButtonUp(MouseButton button)
    {
        using var dpi = DpiScope.Enter();
        TrySend(MouseEvent(CursorPosition(), Flags(button).Up));
        lock (HeldSync) HeldButtons.Remove(button);
    }

    /// <summary>Wheel clicks: positive dy scrolls up, positive dx scrolls right.</summary>
    public static void Scroll(Point screen, int clicksX, int clicksY, SpeedProfile speed, CancellationToken ct)
    {
        using var dpi = DpiScope.Enter();
        MoveTo(screen, speed, ct);
        Thread.Sleep(Math.Min(speed.SettleMs, 20));
        foreach (var (clicks, flag) in new[] { (clicksY, Wheel), (clicksX, HWheel) })
        {
            if (clicks == 0) continue;
            var step = Math.Sign(clicks);
            for (var i = 0; i < Math.Abs(clicks); i++)
            {
                ct.ThrowIfCancellationRequested();
                var input = MouseEvent(screen, flag);
                input.Data.Mouse.MouseData = unchecked((uint)(step * 120));
                Send(input);
                Thread.Sleep(Math.Abs(clicks) > 8 ? 4 : 12);
            }
        }
    }

    /// <summary>Press, follow every path vertex with interpolated motion, hover, release.</summary>
    public static void Drag(IReadOnlyList<Point> path, MouseButton button, IReadOnlyList<KeySpec> modifiers, SpeedProfile speed, CancellationToken ct)
    {
        if (path.Count < 2) throw new ArgumentException("drag requires at least two points.");
        using var dpi = DpiScope.Enter();
        MoveTo(path[0], speed, ct);
        Thread.Sleep(Math.Max(40, speed.SettleMs));
        var (down, up) = Flags(button);
        PressKeys(modifiers);
        Send(MouseEvent(path[0], down));
        lock (HeldSync) HeldButtons.Add(button);
        try
        {
            Thread.Sleep(50);
            var perStep = speed == SpeedProfile.Fast ? 4 : speed == SpeedProfile.Balanced ? 8 : 14;
            for (var segment = 1; segment < path.Count; segment++)
            {
                var from = path[segment - 1];
                var to = path[segment];
                var length = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
                var steps = Math.Clamp((int)(length / 8), 2, 200);
                for (var step = 1; step <= steps; step++)
                {
                    ct.ThrowIfCancellationRequested();
                    Send(MouseEvent(new Point(from.X + (to.X - from.X) * step / steps, from.Y + (to.Y - from.Y) * step / steps), MouseMove));
                    Thread.Sleep(perStep);
                }
            }
            Thread.Sleep(Math.Max(90, speed.SettleMs * 2));
        }
        finally
        {
            TrySend(MouseEvent(path[^1], up));
            lock (HeldSync) HeldButtons.Remove(button);
            ReleaseKeys(modifiers);
        }
    }

    /// <summary>Presses a chord; while it is held, <paramref name="guard"/> runs every 30 ms so a takeover releases the keys at once.</summary>
    public static void PressChord(IReadOnlyList<KeySpec> keys, int holdMs, CancellationToken ct, Action? guard = null)
    {
        PressKeys(keys);
        try
        {
            var deadline = Environment.TickCount64 + holdMs;
            while (holdMs > 0 && deadline - Environment.TickCount64 is > 0 and var left)
            {
                if (ct.WaitHandle.WaitOne((int)Math.Min(left, 30))) ct.ThrowIfCancellationRequested();
                guard?.Invoke();
            }
        }
        finally { ReleaseKeys(keys); }
    }

    /// <summary>
    /// The gap between paced characters. Windows 11 Notepad (and other TSF-based editors) reorders and drops characters
    /// that arrive faster: measured exact 3/3 at ~15 ms per character and 0/3 at 8 ms or less, while WPF, Chromium and
    /// Win32 EDIT controls took 32-character bursts exactly.
    /// </summary>
    public const int PacedGapMs = 15;

    /// <summary>
    /// Types text. <paramref name="paced"/> sends one character (grapheme) per SendInput call with
    /// <see cref="PacedGapMs"/> between them; otherwise characters go in bursts. <paramref name="guard"/> runs before each
    /// burst or key with the number of characters already typed, so a takeover or focus change stops typing at once.
    /// Newlines press Enter, or Shift+Enter with <paramref name="softNewlines"/> (web fields, where Enter can send).
    /// </summary>
    public static int TypeText(string text, SpeedProfile speed, CancellationToken ct, Action<int>? guard = null, bool paced = false,
        bool softNewlines = false)
    {
        var batch = new List<CuNative.Input>(64);
        var typed = 0;
        var pending = 0;
        void Flush()
        {
            if (batch.Count == 0) return;
            guard?.Invoke(typed);
            Send([.. batch]);
            batch.Clear();
            typed += pending;
            pending = 0;
        }
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            ct.ThrowIfCancellationRequested();
            var element = (string)elements.Current;
            if (element is "\r\n" or "\n" or "\r" or "\t")
            {
                Flush();
                guard?.Invoke(typed);
                if (element == "\t") PressChord([new KeySpec(0x09, false)], 0, ct);
                else if (softNewlines) PressChord([new KeySpec(0x10, false), new KeySpec(0x0D, false)], 0, ct);
                else PressChord([new KeySpec(0x0D, false)], 0, ct);
                typed += element.Length;
            }
            else
            {
                foreach (var unit in element)
                {
                    batch.Add(KeyboardEvent(0, unit, KeyUnicode));
                    batch.Add(KeyboardEvent(0, unit, KeyUnicode | KeyUp));
                }
                pending += element.Length;
            }
            if (speed.TypeDelayMs > 0 || paced)
            {
                Flush();
                Thread.Sleep(Math.Max(speed.TypeDelayMs, paced ? PacedGapMs : 0));
            }
            else if (batch.Count >= 64)
            {
                Flush();
                Thread.Sleep(2);
            }
        }
        Flush();
        return typed;
    }

    /// <summary>Focus window classes measured to take burst typing exactly (WPF, Chromium and Electron, Win32 EDIT and WinForms).</summary>
    public static bool BurstSafe(string? focusClass) => focusClass is not null &&
        (focusClass == "Chrome_RenderWidgetHostHWND" || focusClass.StartsWith("HwndWrapper[", StringComparison.Ordinal) ||
         focusClass.Equals("Edit", StringComparison.OrdinalIgnoreCase) || focusClass.Contains(".EDIT.", StringComparison.OrdinalIgnoreCase));

    /// <summary>Browser engines whose page fields may send or submit on Enter; newlines go in as Shift+Enter there.</summary>
    public static bool WebField(string? focusClass) =>
        focusClass is "Chrome_RenderWidgetHostHWND" or "MozillaWindowClass";

    private static readonly object PasteSync = new();
    private static (string? Original, string Placed, long Version)? _pendingRestore;
    private static long _pasteVersion;
    private static readonly string[] PrivacyFormats =
        ["ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard"];

    /// <summary>
    /// Pastes text through the clipboard when the user's clipboard holds only plain text (or nothing). The pasted
    /// text is marked to stay out of clipboard history and cloud sync, and the user's text is restored afterwards.
    /// Returns false (caller types instead) when richer content or privacy-marked text (for example a password)
    /// would have to be held and restored. Back-to-back pastes share one saved original, so the user's clipboard
    /// survives however many pastes overlap.
    /// </summary>
    public static bool TryPaste(string text, CancellationToken ct, Action? guard = null)
    {
        long version;
        lock (PasteSync)
        {
            var pending = _pendingRestore;
            var placed = OnSta(() =>
            {
                var current = System.Windows.Clipboard.GetDataObject();
                var formats = current?.GetFormats(false) ?? [];
                string? original;
                if (pending is { } mine && formats.Length > 0 && System.Windows.Clipboard.ContainsText() &&
                    System.Windows.Clipboard.GetText() == mine.Placed)
                    original = mine.Original;
                else
                {
                    if (formats.Any(format => !IsTextFormat(format))) return (false, (string?)null);
                    original = formats.Length == 0 ? null : System.Windows.Clipboard.GetText();
                }
                var data = new System.Windows.DataObject();
                data.SetData(System.Windows.DataFormats.UnicodeText, text);
                foreach (var format in PrivacyFormats) data.SetData(format, new MemoryStream(new byte[4]));
                System.Windows.Clipboard.SetDataObject(data, true);
                return (true, original);
            });
            if (!placed.Item1) return false;
            version = ++_pasteVersion;
            _pendingRestore = (placed.Item2, text, version);
        }
        try
        {
            guard?.Invoke();
            PressChord([new KeySpec(0x11, false), new KeySpec(0x56, false)], 0, ct);
        }
        finally { ScheduleRestore(version); }
        return true;
    }

    private static void ScheduleRestore(long version) => _ = Task.Run(async () =>
    {
        await Task.Delay(600).ConfigureAwait(false);
        lock (PasteSync)
        {
            if (_pendingRestore is not { } pending || pending.Version != version) return;
            _pendingRestore = null;
            try
            {
                OnSta(() =>
                {
                    if (!System.Windows.Clipboard.ContainsText() || System.Windows.Clipboard.GetText() != pending.Placed) return false;
                    if (pending.Original is null) System.Windows.Clipboard.Clear();
                    else System.Windows.Clipboard.SetDataObject(new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText, pending.Original), true);
                    return true;
                });
            }
            catch (IOException) { }
        }
    }, CancellationToken.None);

    // Privacy-marked text (password managers set these formats) is not plain text: it is typed rather than held and restored.
    private static bool IsTextFormat(string format) => format is "UnicodeText" or "Text" or "OEMText" or "Locale" or "System.String";

    public static T OnSta<T>(Func<T> action)
    {
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            for (var attempt = 0; ; attempt++)
            {
                try { result = action(); return; }
                catch (Exception ex) when (ex is COMException or ExternalException && attempt < 4) { Thread.Sleep(40); }
                catch (Exception ex) { failure = ex; return; }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(5))) throw new IOException("The clipboard is busy.");
        if (failure is COMException or ExternalException) throw new IOException("The clipboard is busy: " + failure.Message);
        if (failure is not null) throw failure;
        return result;
    }

    /// <summary>Releases any key or button this driver still holds, so an aborted step never leaves ctrl/shift down.</summary>
    public static void ReleaseAll()
    {
        KeySpec[] keys;
        MouseButton[] buttons;
        lock (HeldSync)
        {
            keys = [.. HeldKeys];
            buttons = [.. HeldButtons];
            HeldKeys.Clear();
            HeldButtons.Clear();
        }
        using var dpi = DpiScope.Enter();
        foreach (var key in keys) TrySend(KeyboardEvent(key.Vk, '\0', (key.Extended ? KeyExtended : 0) | KeyUp));
        foreach (var button in buttons) TrySend(MouseEvent(CursorPosition(), Flags(button).Up));
    }

    /// <summary>
    /// Any input Jarvis injects lets its next SetForegroundWindow succeed. A reserved virtual key (the one UI Automation
    /// itself uses) does that without the side effects of the classic Alt tap, which toggles the menu bar of whatever
    /// window the user is in.
    /// </summary>
    public static void TapForForegroundUnlock() =>
        TrySend(KeyboardEvent(0xB9, '\0', 0), KeyboardEvent(0xB9, '\0', KeyUp));

    private static void PressKeys(IReadOnlyList<KeySpec> keys)
    {
        foreach (var key in keys)
        {
            Send(KeyboardEvent(key.Vk, '\0', key.Extended ? KeyExtended : 0));
            lock (HeldSync) HeldKeys.Add(key);
        }
    }

    private static void ReleaseKeys(IReadOnlyList<KeySpec> keys)
    {
        for (var i = keys.Count - 1; i >= 0; i--)
        {
            TrySend(KeyboardEvent(keys[i].Vk, '\0', (keys[i].Extended ? KeyExtended : 0) | KeyUp));
            lock (HeldSync) HeldKeys.Remove(keys[i]);
        }
    }

    private static readonly (ushort Vk, string Name)[] Modifiers =
    [
        (0xA0, "left Shift"), (0xA1, "right Shift"), (0xA2, "left Ctrl"), (0xA3, "right Ctrl"),
        (0xA4, "left Alt"), (0xA5, "right Alt"), (0x5B, "left Windows"), (0x5C, "right Windows")
    ];

    /// <summary>
    /// A modifier the user is physically holding (keys Jarvis itself holds are left out), or null. Jarvis' clicks and
    /// keys would combine with it into another shortcut, so input waits for the user to let go.
    /// </summary>
    public static string? UserHeldModifier()
    {
        HashSet<ushort> ours;
        lock (HeldSync) ours = HeldKeys.Select(key => key.Vk).ToHashSet();
        foreach (var (vk, name) in Modifiers)
        {
            if (ours.Contains(vk) || ours.Contains(Generic(vk))) continue;
            if ((CuNative.GetAsyncKeyState(vk) & 0x8000) != 0) return name;
        }
        return null;

        static ushort Generic(ushort vk) => vk switch { 0xA0 or 0xA1 => 0x10, 0xA2 or 0xA3 => 0x11, 0xA4 or 0xA5 => 0x12, _ => vk };
    }

    private static (uint Down, uint Up) Flags(MouseButton button) => button switch
    {
        MouseButton.Right => (RightDown, RightUp),
        MouseButton.Middle => (MiddleDown, MiddleUp),
        _ => (LeftDown, LeftUp)
    };

    /// <summary>
    /// Absolute SendInput coordinates map pixel = floor(N * width / 65536) on the virtual desktop, so the
    /// truncated quotient plus one lands exactly on the requested physical pixel.
    /// </summary>
    internal static (int X, int Y) Normalize(Point screen, Rectangle desk)
    {
        var x = (int)Math.Clamp((long)(screen.X - desk.Left) * 65536 / Math.Max(1, desk.Width) + 1, 0, 65535);
        var y = (int)Math.Clamp((long)(screen.Y - desk.Top) * 65536 / Math.Max(1, desk.Height) + 1, 0, 65535);
        return (x, y);
    }

    private static CuNative.Input MouseEvent(Point screen, uint flags)
    {
        var (x, y) = Normalize(screen, Forms.SystemInformation.VirtualScreen);
        return new CuNative.Input
        {
            Type = InputMouse,
            Data = new CuNative.InputUnion
            {
                Mouse = new CuNative.MouseInput { Dx = x, Dy = y, Flags = flags | MouseMove | Absolute | VirtualDesk, ExtraInfo = Tag }
            }
        };
    }

    private static CuNative.Input KeyboardEvent(ushort vk, char unicode, uint flags) => new()
    {
        Type = InputKeyboard,
        Data = new CuNative.InputUnion
        {
            Keyboard = new CuNative.KeyboardInput
            {
                Vk = vk,
                Scan = vk == 0 ? unicode : (ushort)CuNative.MapVirtualKey(vk, 0),
                Flags = flags,
                ExtraInfo = Tag
            }
        }
    };

    /// <summary>
    /// Sends input and fails when Windows accepts fewer events than given: UIPI (an elevated window in front), a secure
    /// desktop (UAC, lock screen) or another blocker. Whatever is held is let go before the error is raised.
    /// </summary>
    private static void Send(params CuNative.Input[] inputs)
    {
        if (inputs.Length == 0 || TrySend(inputs)) return;
        ReleaseAll();
        throw new Jarvis.Protocol.AgentRequestException("INPUT_BLOCKED",
            "Windows did not accept Jarvis' input (an administrator window, a UAC prompt or the lock screen may be in front). Nothing more was sent; observe again.");
    }

    private static bool TrySend(params CuNative.Input[] inputs) =>
        inputs.Length == 0 || CuNative.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<CuNative.Input>()) == inputs.Length;
}
