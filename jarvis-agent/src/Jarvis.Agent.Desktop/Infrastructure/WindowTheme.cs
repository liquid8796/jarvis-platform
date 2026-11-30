using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Jarvis.Agent.Desktop.Infrastructure;

/// <summary>Matches the native caption to the dark theme on Windows 10 20H1+ and Windows 11. Ignored elsewhere.</summary>
public static class WindowTheme
{
    private const int UseImmersiveDarkMode = 20, BorderColor = 34, CaptionColor = 35, TextColor = 36;

    public static void UseDarkChrome(Window window)
    {
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Apply(window);
        else window.SourceInitialized += (_, _) => Apply(window);
    }

    private static void Apply(Window window)
    {
        if (SystemParameters.HighContrast) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        Set(handle, UseImmersiveDarkMode, 1);
        // COLORREF is 0x00BBGGRR: caption #0E1224, border #283152, text #F1F3FB.
        Set(handle, CaptionColor, 0x0024120E);
        Set(handle, BorderColor, 0x00523128);
        Set(handle, TextColor, 0x00FBF3F1);
    }

    private static void Set(IntPtr handle, int attribute, int value)
    {
        try { _ = DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int)); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
