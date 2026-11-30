using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Styling;

namespace ClearArchive.App;

/// <summary>
/// Matches the Windows 10 title bar to the app theme; Avalonia does this itself only on Windows 11.
/// Windows 10 paints the caption with the value set before the window is first shown, so apply it
/// from the constructor. A change while the window is visible also asks Windows to redraw the frame.
/// </summary>
internal static class TitleBarTheme
{
    private const int UseImmersiveDarkMode = 20;           // Windows 10 2004 and later
    private const int UseImmersiveDarkModeBefore2004 = 19; // Windows 10 1809 to 1909
    private const uint FrameChanged = 0x0020, NoMove = 0x0002, NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010;

    public static void Apply(Window window, bool redraw = false)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;
        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } || hwnd == IntPtr.Zero)
            return;
        var dark = window.ActualThemeVariant == ThemeVariant.Dark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, UseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, UseImmersiveDarkModeBefore2004, ref dark, sizeof(int));
        if (redraw)
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, FrameChanged | NoMove | NoSize | NoZOrder | NoActivate);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
