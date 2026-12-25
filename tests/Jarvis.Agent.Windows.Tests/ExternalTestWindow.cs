using System.Diagnostics;
using System.IO;

namespace Jarvis.Agent.Windows.Tests;

/// <summary>
/// A WPF window hosted by a separate PowerShell process, so UI Automation crosses a process boundary exactly as it
/// does with real applications. Used only by opt-in benchmarks.
/// </summary>
internal sealed class ExternalTestWindow : IDisposable
{
    private readonly Process _process;
    public nint Handle { get; }
    public string Title { get; }
    public string ProcessName => "powershell";

    private ExternalTestWindow(Process process, nint handle, string title)
    {
        _process = process;
        Handle = handle;
        Title = title;
    }

    public object Target => new { app = ProcessName, id = Handle.ToInt64() };

    public static ExternalTestWindow Start(int buttons, int listItems, int width, int height)
    {
        var title = "Jarvis external test " + Guid.NewGuid().ToString("N")[..8];
        var script = $$"""
            Add-Type -AssemblyName PresentationFramework
            $w = New-Object System.Windows.Window
            $w.Title = '{{title}}'; $w.Width = {{width}}; $w.Height = {{height}}; $w.Left = 60; $w.Top = 60
            $w.WindowStartupLocation = 'Manual'; $w.ShowActivated = $false
            $panel = New-Object System.Windows.Controls.StackPanel
            $box = New-Object System.Windows.Controls.TextBox; $box.Width = 320
            [System.Windows.Automation.AutomationProperties]::SetAutomationId($box, 'Input'); $panel.Children.Add($box) | Out-Null
            $apply = New-Object System.Windows.Controls.Button; $apply.Content = 'Apply'; $panel.Children.Add($apply) | Out-Null
            $list = New-Object System.Windows.Controls.ListBox; $list.Height = 120
            for ($i = 0; $i -lt {{listItems}}; $i++) { $list.Items.Add("Item $i") | Out-Null }
            $panel.Children.Add($list) | Out-Null
            $wrap = New-Object System.Windows.Controls.WrapPanel
            for ($i = 0; $i -lt {{buttons}}; $i++) { $b = New-Object System.Windows.Controls.Button; $b.Content = "B$i"; $wrap.Children.Add($b) | Out-Null }
            $scroll = New-Object System.Windows.Controls.ScrollViewer; $scroll.Height = 300; $scroll.Content = $wrap
            $panel.Children.Add($scroll) | Out-Null
            $w.Content = $panel
            $w.Add_ContentRendered({ [Console]::Out.WriteLine((New-Object System.Windows.Interop.WindowInteropHelper($w)).Handle.ToInt64()); [Console]::Out.Flush() })
            $w.ShowDialog() | Out-Null
            """;
        var path = Path.Combine(Path.GetTempPath(), "jarvis-external-window-" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(path, script);
        var process = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -STA -ExecutionPolicy Bypass -File \"{path}\"")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start PowerShell.");
        var line = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        File.Delete(path);
        if (!long.TryParse(line, out var handle)) throw new InvalidOperationException("External test window did not report a handle: " + line);
        Thread.Sleep(300);
        return new ExternalTestWindow(process, (nint)handle, title);
    }

    public void Dispose()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        _process.Dispose();
    }
}
