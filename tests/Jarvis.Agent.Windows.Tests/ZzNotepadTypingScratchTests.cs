using System.Diagnostics;
using System.Windows.Automation;
using Jarvis.Agent.Windows.ComputerUse;
using Xunit.Abstractions;

namespace Jarvis.Agent.Windows.Tests;

public sealed class ZzNotepadTypingScratchTests(ITestOutputHelper output)
{
    private const string Sample =
        "The quick brown fox jumps over the lazy dog, then checks the report at 10:45 (version 2.3.1) and emails it. " +
        "Tiếng Việt có dấu: Hôm nay trời đẹp, chúng ta đi uống cà phê ở Hà Nội nhé! Giá 45.000 đồng. " +
        "Symbols: a+b=c; x*y/z; [brackets] {braces} <angles> \"quotes\" 'single' `tick` ~tilde ^caret %percent & #hash @at. " +
        "Numbers 0123456789 and paths like C:\\Users\\Public\\Documents\\notes.txt keep their backslashes intact. " +
        "Emoji are fine too: 🚀 ✅ and the end of the sample text arrives here without any typing mistakes at all.";

    [Fact]
    public void Typing_strategies_into_windows_11_notepad()
    {
        if (Environment.GetEnvironmentVariable("JARVIS_SCRATCH_NOTEPAD") != "1") return;
        DesktopWindows.EnsureProcessDpiAwareness();
        Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = true });
        nint window = 0;
        for (var i = 0; i < 80 && window == 0; i++)
        {
            Thread.Sleep(100);
            window = DesktopWindows.Enumerate().FirstOrDefault(w => DesktopWindows.ClassName(w.Handle) == "Notepad")?.Handle ?? 0;
        }
        Assert.NotEqual(0, window);
        var pid = DesktopWindows.ProcessId(window);
        try
        {
            Thread.Sleep(1200);
            var root = AutomationElement.FromHandle(window);
            var edit = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "RichEditD2DPT"))
                ?? throw new InvalidOperationException("RichEditD2DPT not found");
            output.WriteLine($"edit control type={edit.Current.ControlType.ProgrammaticName} patterns={string.Join(",", edit.GetSupportedPatterns().Select(p => p.ProgrammaticName))}");
            var focusWindow = (nint)edit.Current.NativeWindowHandle;
            output.WriteLine($"focus hwnd=0x{focusWindow:X} class={DesktopWindows.ClassName(focusWindow)}");
            var strategies = new (string Name, Action<string> Type)[]
            {
                ("PostMessage WM_CHAR, no gap", text => Messages(focusWindow, text, post: true)),
                ("SendMessageTimeout WM_CHAR", text => Messages(focusWindow, text, post: false)),
                ("per char SendInput, 16 ms spin", text => PerChar(text, 16)),
            };
            foreach (var (name, type) in strategies)
            {
                var exact = 0;
                var details = new List<string>();
                for (var run = 0; run < 3; run++)
                {
                    Assert.True(DesktopWindows.Activate(window), "activate");
                    edit.SetFocus();
                    Thread.Sleep(150);
                    DesktopInput.PressChord([new KeySpec(0x11, false), new KeySpec(0x41, false)], 0, CancellationToken.None);
                    DesktopInput.PressChord([new KeySpec(0x2E, true)], 0, CancellationToken.None);
                    Thread.Sleep(250);
                    var before = Read(edit);
                    if (before.Length != 0) { details.Add($"not cleared ({before.Length})"); continue; }
                    if (!DesktopWindows.ForegroundBelongsTo(window)) { details.Add("not foreground"); continue; }
                    var timer = Stopwatch.StartNew();
                    type(Sample);
                    var typedMs = timer.ElapsedMilliseconds;
                    Thread.Sleep(1500);
                    var after = Read(edit);
                    var distance = Distance(Sample, after);
                    if (distance == 0) exact++;
                    details.Add($"{typedMs} ms, len {after.Length}/{Sample.Length}, edit distance {distance}");
                }
                output.WriteLine($"{name}: exact {exact}/3 -> {string.Join(" | ", details)}");
            }
            Assert.True(DesktopWindows.Activate(window));
            DesktopInput.PressChord([new KeySpec(0x11, false), new KeySpec(0x41, false)], 0, CancellationToken.None);
            DesktopInput.PressChord([new KeySpec(0x2E, true)], 0, CancellationToken.None);
            Thread.Sleep(300);
        }
        finally
        {
            foreach (var process in Process.GetProcessesByName("Notepad").Where(p => p.Id == pid)) process.Kill();
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint msg, nint w, nint l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint SendMessageTimeout(nint hwnd, uint msg, nint w, nint l, uint flags, uint timeout, out nint result);

    private static nint FocusWindow(nint top)
    {
        var info = new GuiThreadInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<GuiThreadInfo>() };
        var thread = GetWindowThreadProcessId(top, out _);
        return GetGUIThreadInfo(thread, ref info) && info.Focus != 0 ? info.Focus : top;
    }

    private static void Messages(nint hwnd, string text, bool post)
    {
        foreach (var unit in text)
        {
            if (post) PostMessage(hwnd, 0x0102, unit, 1);
            else SendMessageTimeout(hwnd, 0x0102, unit, 1, 0x0002, 2000, out _);
        }
    }

    private static void PerChar(string text, double gapMs) => Chunked(text, 1, gapMs);

    private static void Chunked(string text, int size, double gapMs)
    {
        var elements = new List<string>();
        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext()) elements.Add((string)enumerator.Current);
        for (var i = 0; i < elements.Count; i += size)
        {
            DesktopInput.TypeText(string.Concat(elements.Skip(i).Take(size)), SpeedProfile.Fast, CancellationToken.None);
            if (gapMs > 0)
            {
                var spin = Stopwatch.StartNew();
                while (spin.Elapsed.TotalMilliseconds < gapMs) Thread.SpinWait(50);
            }
        }
    }

    private static string Read(AutomationElement edit)
    {
        if (edit.TryGetCurrentPattern(TextPattern.Pattern, out var text) && text is TextPattern pattern)
            return pattern.DocumentRange.GetText(-1).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        if (edit.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && value is ValuePattern valuePattern)
            return valuePattern.Current.Value.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        throw new InvalidOperationException("no text pattern");
    }

    private static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
