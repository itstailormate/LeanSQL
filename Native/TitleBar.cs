using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LeanSQL.Native;

/// <summary>Tells Windows 10 (20H1+) or 11 to draw the title bar of a window in dark or light colours.</summary>
public static class TitleBar
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void SetDark(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var value = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
    }
}
