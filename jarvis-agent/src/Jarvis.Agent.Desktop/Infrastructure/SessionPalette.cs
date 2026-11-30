using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace Jarvis.Agent.Desktop.Infrastructure;

/// <summary>Pages use dynamic semantic tokens and follow Windows high-contrast changes.</summary>
public static class SessionPalette
{
    private static readonly string[] Surfaces = ["Bg", "Panel", "Side", "PanelRaised", "Hover", "Input", "AccentSoft", "SuccessSoft", "DangerSoft",
        "WarningSoft", "InfoSoft", "PinkSoft", "BlueSoft", "SidebarGradient", "HeroGradient", "ArmedGradient", "HeroGlow"];
    private static readonly string[] Inks = ["Text", "Muted", "Subtle", "Line", "Danger", "Warning", "Success", "Info", "Pink", "Blue", "CardBorder", "BorderMidBrush",
        "OnHero", "OnHeroMuted", "OnHeroAccent"];
    private static readonly string[] Accents = ["Accent", "AccentBright", "BrandGradient", "PrimaryGradient"];
    private static Application? _application;
    private static readonly Dictionary<string, object> Original = new();
    public static void EnsureInitialized()
    {
        if (Application.Current is not { } app || ReferenceEquals(_application, app)) return;
        _application = app;
        foreach (var key in Surfaces.Concat(Inks).Concat(Accents).Append("OnAccent"))
            Original[key] = app.FindResource(key);
        SystemParameters.StaticPropertyChanged += Changed;
        app.Exit += (_, _) => SystemParameters.StaticPropertyChanged -= Changed;
        Apply();
    }
    private static void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) _application?.Dispatcher.InvokeAsync(Apply);
    }
    private static void Apply()
    {
        if (_application is not { } app) return;
        if (!SystemParameters.HighContrast)
        {
            foreach (var pair in Original) app.Resources[pair.Key] = pair.Value;
            return;
        }
        foreach (var key in Surfaces) app.Resources[key] = SystemColors.WindowBrush;
        foreach (var key in Inks) app.Resources[key] = SystemColors.WindowTextBrush;
        foreach (var key in Accents) app.Resources[key] = SystemColors.HighlightBrush;
        app.Resources["OnAccent"] = SystemColors.HighlightTextBrush;
    }
}
