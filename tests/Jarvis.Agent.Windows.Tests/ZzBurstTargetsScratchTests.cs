using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using Jarvis.Agent.Windows.ComputerUse;
using Xunit.Abstractions;

namespace Jarvis.Agent.Windows.Tests;

public sealed class ZzBurstTargetsScratchTests(ITestOutputHelper output)
{
    private const string Sample =
        "The quick brown fox jumps over the lazy dog, then checks the report at 10:45 (version 2.3.1) and emails it. " +
        "Tiếng Việt có dấu: Hôm nay trời đẹp, chúng ta đi uống cà phê ở Hà Nội nhé! Giá 45.000 đồng. " +
        "Symbols: a+b=c; x*y/z; [brackets] {braces} <angles> \"quotes\" 'single' `tick` ~tilde ^caret %percent & #hash @at. " +
        "Numbers 0123456789 and paths like C:\\Users\\Public\\Documents\\notes.txt keep their backslashes intact. " +
        "Emoji are fine too: 🚀 ✅ and the end of the sample text arrives here without any typing mistakes at all.";

    [Fact]
    public void Fast_bursts_against_common_text_stacks()
    {
        if (Environment.GetEnvironmentVariable("JARVIS_SCRATCH_BURST") != "1") return;
        DesktopWindows.EnsureProcessDpiAwareness();
        using (var wpf = ExternalTestWindow.Start(buttons: 2, listItems: 2, width: 700, height: 500))
            Measure("WPF TextBox", wpf.Handle, root => root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Input")));

        var script = Path.Combine(Path.GetTempPath(), "jarvis-winforms-" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(script, """
            Add-Type -AssemblyName System.Windows.Forms
            $f = New-Object System.Windows.Forms.Form; $f.Text = 'Jarvis WinForms burst'; $f.Width = 900; $f.Height = 300; $f.StartPosition = 'Manual'; $f.Left = 80; $f.Top = 80
            $t = New-Object System.Windows.Forms.TextBox; $t.Multiline = $true; $t.Width = 860; $t.Height = 220; $t.Name = 'Box'; $f.Controls.Add($t)
            $f.Add_Shown({ [Console]::Out.WriteLine($f.Handle.ToInt64()); [Console]::Out.Flush() })
            [System.Windows.Forms.Application]::Run($f)
            """);
        using (var forms = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -STA -ExecutionPolicy Bypass -File \"{script}\"")
               { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!)
        {
            var handle = (nint)long.Parse(forms.StandardOutput.ReadLine()!);
            File.Delete(script);
            Thread.Sleep(600);
            Measure("WinForms TextBox (Win32 EDIT)", handle, root => root.FindFirst(TreeScope.Descendants, new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document))));
            forms.Kill(true);
        }

        var edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        if (!File.Exists(edge)) { output.WriteLine("Edge not found"); return; }
        var profile = Path.Combine(Path.GetTempPath(), "jarvis-edge-" + Guid.NewGuid().ToString("N"));
        var page = Path.Combine(Path.GetTempPath(), "jarvis-burst-" + Guid.NewGuid().ToString("N") + ".html");
        File.WriteAllText(page, "<html><head><title>Jarvis burst page</title></head><body><textarea id=t aria-label=Box style='width:95vw;height:80vh' autofocus></textarea></body></html>");
        var browser = Process.Start(new ProcessStartInfo(edge, $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --disable-features=msEdgeSidebarV2 --app=\"file:///{page.Replace('\\', '/')}\" --window-size=900,600")
            { UseShellExecute = false })!;
        try
        {
            nint window = 0;
            for (var i = 0; i < 100 && window == 0; i++)
            {
                Thread.Sleep(150);
                window = DesktopWindows.Enumerate().FirstOrDefault(w => w.Title.Contains("Jarvis burst page", StringComparison.Ordinal))?.Handle ?? 0;
            }
            if (window == 0) { output.WriteLine("Edge window not found"); return; }
            Thread.Sleep(1500);
            Measure("Chromium textarea", window, root => root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit), new PropertyCondition(AutomationElement.NameProperty, "Box"))));
        }
        finally
        {
            try { browser.Kill(true); } catch (Exception) { }
            Thread.Sleep(800);
            try { Directory.Delete(profile, true); } catch (Exception) { }
            File.Delete(page);
        }
    }

    private void Measure(string name, nint window, Func<AutomationElement, AutomationElement?> find)
    {
        AutomationElement? edit = null;
        for (var attempt = 0; attempt < 25 && edit is null; attempt++)
        {
            try { edit = find(AutomationElement.FromHandle(window)); }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException) { }
            if (edit is null) Thread.Sleep(200);
        }
        if (edit is null) { output.WriteLine($"{name}: edit not found"); return; }
        var exact = 0;
        var details = new List<string>();
        for (var run = 0; run < 3; run++)
        {
            if (!DesktopWindows.Activate(window)) { details.Add("activate failed"); continue; }
            edit.SetFocus();
            Thread.Sleep(200);
            DesktopInput.PressChord([new KeySpec(0x11, false), new KeySpec(0x41, false)], 0, CancellationToken.None);
            DesktopInput.PressChord([new KeySpec(0x2E, true)], 0, CancellationToken.None);
            Thread.Sleep(300);
            if (Read(edit).Length != 0) { details.Add("not cleared"); continue; }
            var timer = Stopwatch.StartNew();
            DesktopInput.TypeText(Sample, SpeedProfile.Fast, CancellationToken.None);
            var ms = timer.ElapsedMilliseconds;
            Thread.Sleep(1200);
            var after = Read(edit);
            var distance = Distance(Sample, after);
            if (distance == 0) exact++;
            details.Add($"{ms} ms, len {after.Length}/{Sample.Length}, distance {distance}");
        }
        output.WriteLine($"{name}: fast bursts exact {exact}/3 -> {string.Join(" | ", details)}");
    }

    private static string Read(AutomationElement edit)
    {
        if (edit.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && value is ValuePattern valuePattern)
            return valuePattern.Current.Value.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        if (edit.TryGetCurrentPattern(TextPattern.Pattern, out var text) && text is TextPattern pattern)
            return pattern.DocumentRange.GetText(-1).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        return "";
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
