using System.Windows;
using System.Windows.Threading;
using LeanSQL.Services;
using LeanSQL.Views;

namespace LeanSQL;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        Settings = AppSettings.Load();
        Theme.Apply(Settings.Theme);
        AlwaysEncryptedKeys.Register();
        base.OnStartup(e);

        // Parse the other theme while the app is idle, so the first switch is quick.
        var other = Settings.Theme == ThemeKind.Dark ? ThemeKind.Light : ThemeKind.Dark;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Theme.Preload(other));
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the app (and the user's unsaved queries) alive on unexpected errors.
        ThemedDialog.Notify(null, DialogKind.Error, "Something went wrong", e.Exception.Message);
        e.Handled = true;
    }
}
