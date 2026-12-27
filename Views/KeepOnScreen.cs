using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace LeanSQL.Views;

/// <summary>For a dialog whose height follows its content. Its buttons stay on the screen when the user adds rows.</summary>
public static class KeepOnScreen
{
    public static void Attach(Window dialog)
    {
        dialog.Loaded += (_, _) => Fit(dialog);
        dialog.SizeChanged += (_, _) => Fit(dialog);
    }

    private static void Fit(Window dialog)
    {
        if (!dialog.IsLoaded) return; // it has no position yet
        var area = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(dialog).Handle).WorkingArea; // without the taskbar, in pixels
        var scale = VisualTreeHelper.GetDpi(dialog).DpiScaleY;
        dialog.MaxHeight = Math.Min(dialog.MaxHeight, area.Height / scale);
        dialog.Top = Top(dialog.Top, dialog.ActualHeight, area.Top / scale, area.Bottom / scale);
    }

    /// <summary>The top edge that keeps the bottom edge on the screen. If the dialog does not move, it is the same number.</summary>
    internal static double Top(double top, double height, double screenTop, double screenBottom) =>
        Math.Max(screenTop, Math.Min(top, screenBottom - height));
}
