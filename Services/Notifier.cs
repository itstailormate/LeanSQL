using System.Drawing;
using WinForms = System.Windows.Forms;

namespace LeanSQL.Services;

/// <summary>
/// Windows notifications ("Query 3 finished"). Uses a tray icon's balloon, which Windows 10 and 11 show as
/// a regular notification (and keep in the notification centre), so no packaging or extra library is needed.
/// The tray icon only exists while a notification is up.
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
            // Notifications are a nicety: never let them break a finished query.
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
        System.Windows.Application.Current.Exit += (_, _) => icon.Dispose(); // no ghost icon after closing
        return icon;
    }
}
