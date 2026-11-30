using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Jarvis.Agent.Core;
using Jarvis.Agent.Desktop.Infrastructure;
using Jarvis.Agent.Windows;
using Jarvis.Protocol;
using JarvisCode.Core.Tools.BuiltIn;
namespace Jarvis.Agent.Desktop.Services;
public sealed class LocalPrompts(Window owner, ToolPermissionPolicy permissions, ToolPermissionStore permissionStore) : IApprovalService, IUserQuestions
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    public async Task<bool> ApproveAsync(ToolDescriptor tool, JsonElement arguments, CancellationToken ct)
    {
        await _serial.WaitAsync(ct);
        try
        {
            return await owner.Dispatcher.InvokeAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                var window = Create("Approve one action", "\uEA18", "An authorized remote client requested this action. Review the exact arguments and deny anything you did not intend.", out var panel, out var footer);
                panel.Children.Add(Caption("REQUESTED TOOL"));
                panel.Children.Add(new Border
                {
                    Background = Brush("AccentSoft"), BorderBrush = Brush("AccentBright"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 16), HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock { Text = tool.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Brush("AccentBright"), TextWrapping = TextWrapping.Wrap }
                });
                if (ToolPermissionPolicy.SupportsPermanentApproval(tool.Id))
                    panel.Children.Add(Notice("\uE7BA", "Always approve permanently allows future requests for this tool on this device without another Jarvis permission prompt. You can revoke it later in Tool permissions.", "Warning", "WarningSoft"));
                panel.Children.Add(Caption("EXACT ARGUMENTS"));
                var argumentsBox = new TextBox { Text = JsonSerializer.Serialize(arguments, new JsonSerializerOptions { WriteIndented = true }),
                    IsReadOnly = true, Height = 240, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
                System.Windows.Automation.AutomationProperties.SetName(argumentsBox, "Requested tool arguments");
                panel.Children.Add(argumentsBox);
                var deny = new Button { Content = "Deny", IsCancel = true, IsDefault = true, MinWidth = 96, Margin = new Thickness(0, 0, 10, 0) };
                var allow = new Button { Content = "Approve once", MinWidth = 120, Style = (Style)owner.FindResource("Primary") };
                deny.Click += (_, _) => window.DialogResult = false;
                allow.Click += (_, _) => window.DialogResult = true;
                footer.Children.Add(deny);
                if (ToolPermissionPolicy.SupportsPermanentApproval(tool.Id))
                {
                    allow.Margin = new Thickness(0, 0, 10, 0);
                    var always = new Button
                    {
                        Content = "Always approve", Background = Brush("WarningSoft"), Foreground = Brush("Warning"), BorderBrush = Brush("Warning"),
                        ToolTip = "Permanently approve this exact tool on this device until revoked in Tool permissions."
                    };
                    always.Click += (_, _) =>
                    {
                        try
                        {
                            var next = permissions.AlwaysApprovedConstrainedTools.Append(tool.Id).Distinct(StringComparer.Ordinal).ToArray();
                            permissionStore.Save(new ToolPermissionSettings(
                                permissions.FullPermissionTools,
                                next,
                                permissions.AllowWindowsElevation));
                            permissions.GrantAlwaysApprovedConstrainedTool(tool.Id);
                            window.DialogResult = true;
                        }
                        catch (Exception ex)
                        {
                            ThemedDialog.Inform(window, "Approval not saved", "Could not save permanent approval. The action was not approved.\n\n" + ex.Message, error: true);
                        }
                    };
                    footer.Children.Add(allow);
                    footer.Children.Add(always);
                }
                else footer.Children.Add(allow);
                window.Loaded += (_, _) => deny.Focus();
                using var registration = ct.Register(() => owner.Dispatcher.BeginInvoke(() => { if (window.IsLoaded) window.Close(); }));
                return window.ShowDialog() == true && !ct.IsCancellationRequested;
            });
        }
        finally { _serial.Release(); }
    }
    public async Task<UserQuestionAnswers?> AskAsync(IReadOnlyList<UserQuestion> questions, CancellationToken ct)
    {
        await _serial.WaitAsync(ct);
        try
        {
            return await owner.Dispatcher.InvokeAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                var window = Create("Jarvis needs your input", "\uE8F2", "Your AI client asked a question. Pick an option or type your own answer.", out var panel, out var footer);
                var entries = new List<(UserQuestion Question, List<CheckBox> Checks, TextBox Other)>();
                foreach (var question in questions)
                {
                    var card = new StackPanel();
                    card.Children.Add(new TextBlock { Text = question.Question, FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
                    var checks = new List<CheckBox>();
                    foreach (var option in question.Options)
                    {
                        var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
                        label.Inlines.Add(new Run(option.Label) { FontWeight = FontWeights.SemiBold });
                        if (!string.IsNullOrWhiteSpace(option.Description))
                        {
                            label.Inlines.Add(new LineBreak());
                            label.Inlines.Add(new Run(option.Description) { Foreground = Brush("Muted"), FontSize = 12 });
                        }
                        var box = new CheckBox { Content = label, Tag = option.Label, Margin = new Thickness(0, 10, 0, 0) };
                        box.Checked += (_, _) => { if (!question.MultiSelect) foreach (var other in checks.Where(c => c != box)) other.IsChecked = false; };
                        checks.Add(box); card.Children.Add(box);
                    }
                    card.Children.Add(Caption("OR TYPE YOUR OWN ANSWER"));
                    var otherText = new TextBox { ToolTip = "Optional custom answer" };
                    System.Windows.Automation.AutomationProperties.SetName(otherText, "Custom answer for: " + question.Question);
                    card.Children.Add(otherText);
                    panel.Children.Add(new Border
                    {
                        Background = Brush("Panel"), BorderBrush = Brush("CardBorder"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16),
                        Padding = new Thickness(18, 16, 18, 18), Margin = new Thickness(0, 0, 0, 14), Child = card
                    });
                    entries.Add((question, checks, otherText));
                }
                var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 96, Margin = new Thickness(0, 0, 10, 0) };
                var submit = new Button { Content = "Submit answers", MinWidth = 130, Style = (Style)owner.FindResource("Primary") };
                submit.Click += (_, _) => window.DialogResult = true; footer.Children.Add(cancel); footer.Children.Add(submit);
                using var registration = ct.Register(() => owner.Dispatcher.BeginInvoke(() => { if (window.IsLoaded) window.Close(); }));
                if (window.ShowDialog() != true || ct.IsCancellationRequested) return null;
                return new UserQuestionAnswers(entries.ToDictionary(e => e.Question.Question,
                    e => string.IsNullOrWhiteSpace(e.Other.Text) ? string.Join(", ", e.Checks.Where(c => c.IsChecked == true).Select(c => (string)c.Tag)) : e.Other.Text));
            });
        }
        finally { _serial.Release(); }
    }
    private Brush Brush(string key) => (Brush)owner.FindResource(key);
    private TextBlock Caption(string text) => new() { Text = text, Style = (Style)owner.FindResource("Caption"), Margin = new Thickness(0, 14, 0, 7) };
    private Border Notice(string glyph, string text, string tone, string background)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new TextBlock { Text = glyph, Style = (Style)owner.FindResource("Glyph"), FontSize = 15, Foreground = Brush(tone), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) });
        var copy = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brush(tone) };
        Grid.SetColumn(copy, 1); grid.Children.Add(copy);
        return new Border { Background = Brush(background), BorderBrush = Brush(tone), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 4), Child = grid };
    }
    private Window Create(string title, string glyph, string subtitle, out StackPanel panel, out StackPanel footer)
    {
        var window = new Window { Title = title + " · Jarvis Agent", Icon = owner.Icon, Width = 660, Height = 640, MinWidth = 480, MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true };
        if (owner.IsVisible) { window.Owner = owner; window.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        WindowTheme.UseDarkChrome(window);
        var root = new DockPanel();
        var heading = new Grid();
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        heading.Children.Add(new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(16), VerticalAlignment = VerticalAlignment.Top, Background = Brush("BrandGradient"),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = glyph, Style = (Style)owner.FindResource("Glyph"), FontSize = 21, Foreground = Brushes.White }
        });
        var titles = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "JARVIS AGENT", Style = (Style)owner.FindResource("Eyebrow"), Foreground = Brush("OnHeroAccent") });
        titles.Children.Add(new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Brush("OnHero"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
        titles.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = Brush("OnHeroMuted"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(titles, 1); heading.Children.Add(titles);
        var header = new Border { Background = Brush("HeroGradient"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(26, 22, 26, 20), Child = heading };
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var footerBar = new Border { BorderBrush = Brush("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(26, 14, 26, 18), Child = footer };
        DockPanel.SetDock(footerBar, Dock.Bottom); root.Children.Add(footerBar);
        panel = new StackPanel { Margin = new Thickness(26, 10, 26, 16) };
        root.Children.Add(new ScrollViewer { Content = panel });
        window.Content = root;
        return window;
    }
}
