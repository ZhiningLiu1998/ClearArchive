using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Styling;

namespace ClearArchive.App;

/// <summary>Matches the Windows 10 title bar to the app theme; Avalonia does this itself only on Windows 11.</summary>
internal static class TitleBarTheme
{
    private const int UseImmersiveDarkMode = 20;           // Windows 10 2004 and later
    private const int UseImmersiveDarkModeBefore2004 = 19; // Windows 10 1809 to 1909

    public static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;
        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } || hwnd == IntPtr.Zero)
            return;
        var dark = window.ActualThemeVariant == ThemeVariant.Dark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, UseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, UseImmersiveDarkModeBefore2004, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
