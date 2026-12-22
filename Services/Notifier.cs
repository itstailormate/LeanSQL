using System.Drawing;
using WinForms = System.Windows.Forms;

namespace LeanSQL.Services;

/// <summary>
/// Windows notifications ("Query 3 finished"). This class uses the balloon of a tray icon. Windows 10 and 11 show it as
/// a usual notification (and keep it in the notification centre). Thus, no packaging or additional library is necessary.
/// The tray icon is there only while a notification shows.
/// </summary>
public static class Notifier
{
    private static WinForms.NotifyIcon? _icon;
    private static Action? _onClick;

    public static void Show(string title, string text, bool isError, Action onClick)
    {
        try
        {
            var icon = _icon ??= Create();
            _onClick = onClick;
            icon.Visible = true;
            icon.ShowBalloonTip(5000, title, text, isError ? WinForms.ToolTipIcon.Error : WinForms.ToolTipIcon.Info);
        }
        catch (Exception)
        {
            // Notifications are not important. Do not let them cause a failure of a completed query.
        }
    }

    private static WinForms.NotifyIcon Create()
    {
        var icon = new WinForms.NotifyIcon
        {
            Text = "LeanSQL",
            Icon = Environment.ProcessPath is { } exe ? Icon.ExtractAssociatedIcon(exe) : SystemIcons.Application
        };
        icon.BalloonTipClicked += (_, _) =>
        {
            icon.Visible = false;
            _onClick?.Invoke();
        };
        icon.BalloonTipClosed += (_, _) => icon.Visible = false;
        icon.Click += (_, _) =>
        {
            icon.Visible = false;
            _onClick?.Invoke();
        };
        System.Windows.Application.Current.Exit += (_, _) => icon.Dispose(); // no old icon stays after the close
        return icon;
    }
}
