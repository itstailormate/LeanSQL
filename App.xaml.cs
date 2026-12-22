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

        // Parse the other theme when the app is idle. Then the first theme change is fast.
        var other = Settings.Theme == ThemeKind.Dark ? ThemeKind.Light : ThemeKind.Dark;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Theme.Preload(other));
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the app open if an unexpected error occurs. This keeps the unsaved queries of the user.
        ThemedDialog.Notify(null, DialogKind.Error, "Something went wrong", e.Exception.Message);
        e.Handled = true;
    }
}
