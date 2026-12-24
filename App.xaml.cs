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

        // Rows of large results that a crash of Windows left on the disk. If this fails, the app tries again at the next start.
        _ = Task.Run(() => TempStore.DeleteLeftovers());
    }

    /// <summary>Deletes the settings file. Open windows and tabs use the default settings immediately.</summary>
    /// <exception cref="System.IO.IOException">The app cannot delete the file. Then the settings do not change.</exception>
    public static void ResetSettings()
    {
        AppSettings.DeleteFile();
        Settings = new AppSettings();
        KeyBindings.Reload();
        Theme.Apply(Settings.Theme);
        Settings.RaiseSaved();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the app open if an unexpected error occurs. This keeps the unsaved queries of the user.
        ThemedDialog.Notify(null, DialogKind.Error, "Something went wrong", e.Exception.Message);
        e.Handled = true;
    }
}
