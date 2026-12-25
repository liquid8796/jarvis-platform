using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Jarvis.Agent.Windows.Tests;

/// <summary>
/// A real top-level WPF window on its own STA dispatcher, used to exercise computer_use against
/// live UI Automation without driving other applications on the developer's desktop.
/// </summary>
internal sealed class TestUiWindow : IDisposable
{
    private readonly Thread _thread;
    private readonly Dispatcher _dispatcher;
    private readonly Window _window;

    public nint Handle { get; }
    public string Title { get; }
    public string ProcessName { get; } = System.Diagnostics.Process.GetCurrentProcess().ProcessName;

    private TestUiWindow(Thread thread, Dispatcher dispatcher, Window window, nint handle, string title)
    {
        _thread = thread;
        _dispatcher = dispatcher;
        _window = window;
        Handle = handle;
        Title = title;
    }

    public static TestUiWindow Start(int extraButtons = 0, int listItems = 5, int width = 900, int height = 700)
    {
        var title = "Jarvis computer_use test " + Guid.NewGuid().ToString("N")[..8];
        var ready = new TaskCompletionSource<(Dispatcher, Window, nint)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var window = Build(title, extraButtons, listItems, width, height);
                window.Show();
                var handle = new WindowInteropHelper(window).Handle;
                ready.SetResult((Dispatcher.CurrentDispatcher, window, handle));
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                ready.TrySetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        var (dispatcher, window, handle) = ready.Task.GetAwaiter().GetResult();
        return new TestUiWindow(thread, dispatcher, window, handle, title);
    }

    public T Invoke<T>(Func<Window, T> action) => _dispatcher.Invoke(() => action(_window));

    public string ReadText(string automationId) => Invoke(window =>
        FindByAutomationId(window, automationId) switch
        {
            TextBox box => box.Text,
            TextBlock block => block.Text,
            CheckBox check => check.IsChecked == true ? "checked" : "unchecked",
            ListBox list => list.SelectedItem is ListBoxItem item ? item.Content?.ToString() ?? "" : "",
            _ => throw new InvalidOperationException("Unknown test element " + automationId)
        });

    public object Target => new { app = ProcessName, id = Handle.ToInt64() };

    public void Dispose()
    {
        try
        {
            _dispatcher.Invoke(() => _window.Close());
            _dispatcher.InvokeShutdown();
        }
        catch (Exception) { }
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private static Window Build(string title, int extraButtons, int listItems, int width, int height)
    {
        var result = new TextBlock { Text = "idle", Margin = new Thickness(4) };
        AutomationProperties.SetAutomationId(result, "Result");
        var input = new TextBox { Width = 320, Margin = new Thickness(4) };
        AutomationProperties.SetAutomationId(input, "Input");
        AutomationProperties.SetName(input, "Message");
        var apply = new Button { Content = "Apply", Margin = new Thickness(4), Padding = new Thickness(12, 4, 12, 4) };
        AutomationProperties.SetAutomationId(apply, "Apply");
        apply.Click += (_, _) => result.Text = "applied:" + input.Text;
        var send = new Button { Content = "Send message", Margin = new Thickness(4), Padding = new Thickness(12, 4, 12, 4) };
        AutomationProperties.SetAutomationId(send, "Send");
        send.Click += (_, _) => result.Text = "sent:" + input.Text;
        var check = new CheckBox { Content = "Enable feature", Margin = new Thickness(4) };
        AutomationProperties.SetAutomationId(check, "Enable");
        var list = new ListBox { Height = 120, Margin = new Thickness(4) };
        AutomationProperties.SetAutomationId(list, "Items");
        for (var i = 0; i < listItems; i++) list.Items.Add(new ListBoxItem { Content = "Item " + i });
        var wrap = new WrapPanel { Margin = new Thickness(4) };
        for (var i = 0; i < extraButtons; i++)
            wrap.Children.Add(new Button { Content = "B" + i, Margin = new Thickness(1), Padding = new Thickness(2) });
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "Jarvis test surface", FontSize = 18, Margin = new Thickness(4) });
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(apply);
        buttons.Children.Add(send);
        panel.Children.Add(buttons);
        panel.Children.Add(check);
        panel.Children.Add(result);
        panel.Children.Add(list);
        panel.Children.Add(new ScrollViewer { Content = wrap, Height = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return new Window
        {
            Title = title,
            Width = width,
            Height = height,
            Left = 40,
            Top = 40,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false,
            Content = panel
        };
    }

    private static FrameworkElement? FindByAutomationId(DependencyObject root, string automationId)
    {
        if (root is FrameworkElement element && AutomationProperties.GetAutomationId(element) == automationId) return element;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId(child, automationId) is { } match) return match;
        return null;
    }
}
