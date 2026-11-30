using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Jarvis.Agent.Desktop.Infrastructure;

/// <summary>Themed replacement for MessageBox. Cancel is the default button and Esc always declines.</summary>
public static class ThemedDialog
{
    public static bool Confirm(Window owner, string title, string message, string confirmLabel, bool danger = false, string? glyph = null) =>
        Show(owner, title, message, confirmLabel, "Cancel", glyph ?? (danger ? "\uE7BA" : "\uE946"), danger) == true;

    public static void Inform(Window owner, string title, string message, bool error = false) =>
        Show(owner, title, message, null, "OK", error ? "\uE783" : "\uE946", error);

    private static bool? Show(Window owner, string title, string message, string? confirmLabel, string cancelLabel, string glyph, bool danger)
    {
        var app = Application.Current;
        Brush Brush(string key) => (Brush)app.FindResource(key);
        var window = new Window
        {
            Title = title + " · Jarvis Agent", Icon = owner.Icon, Width = 580, SizeToContent = SizeToContent.Height, MaxHeight = 680,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = !owner.IsVisible, WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        if (owner.IsVisible) { window.Owner = owner; window.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        WindowTheme.UseDarkChrome(window);

        var root = new DockPanel();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var footerBar = new Border { Padding = new Thickness(24, 14, 24, 18), BorderBrush = Brush("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = footer };
        DockPanel.SetDock(footerBar, Dock.Bottom);
        root.Children.Add(footerBar);

        var body = new Grid { Margin = new Thickness(24, 22, 24, 18) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(15), VerticalAlignment = VerticalAlignment.Top,
            Background = Brush(danger ? "DangerSoft" : "AccentSoft"),
            Child = new TextBlock { Text = glyph, Style = (Style)app.FindResource("Glyph"), FontSize = 20, Foreground = Brush(danger ? "Danger" : "AccentBright") }
        });
        var copy = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        Grid.SetColumn(copy, 1);
        copy.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        copy.Children.Add(new TextBox { Text = message, Style = (Style)app.FindResource("SelectableText"), FontSize = 13, Margin = new Thickness(0, 10, 0, 0), MaxHeight = 440 });
        body.Children.Add(copy);
        root.Children.Add(body);
        window.Content = root;

        var cancel = new Button { Content = cancelLabel, IsCancel = true, IsDefault = true, MinWidth = 96 };
        cancel.Click += (_, _) => window.DialogResult = false;
        footer.Children.Add(cancel);
        if (confirmLabel is not null)
        {
            var confirm = new Button { Content = confirmLabel, MinWidth = 112, Margin = new Thickness(10, 0, 0, 0), Style = (Style)app.FindResource(danger ? "DangerButton" : "Primary") };
            confirm.Click += (_, _) => window.DialogResult = true;
            footer.Children.Add(confirm);
        }
        window.Loaded += (_, _) => cancel.Focus();
        return window.ShowDialog();
    }
}
