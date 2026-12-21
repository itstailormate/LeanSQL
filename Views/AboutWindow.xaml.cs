using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using LeanSQL.Services;

namespace LeanSQL.Views;

public partial class AboutWindow : Window
{
    /// <summary>The GitHub repository. Empty until the repository is published; the link then shows as not set yet.</summary>
    private const string SourceUrl = "";

    public AboutWindow()
    {
        InitializeComponent();
        Theme.Attach(this);
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version is null ? "" : $"Version {version.Major}.{version.Minor}.{version.Build}";
        DataText.Text = AppData.Folder;

        if (Uri.TryCreate(SourceUrl, UriKind.Absolute, out var source))
        {
            SourceLink.NavigateUri = source;
            SourceLink.ToolTip = SourceUrl;
        }
        else
        {
            SourceLink.IsEnabled = false;
            SourceLink.ToolTip = "Link not set yet";
        }
    }

    private void SourceLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = e.Uri.AbsoluteUri, UseShellExecute = true });
        e.Handled = true;
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppData.Folder);
        Process.Start(new ProcessStartInfo { FileName = AppData.Folder, UseShellExecute = true });
    }
}
