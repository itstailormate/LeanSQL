using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using LeanSQL.Services;

namespace LeanSQL.Views;

public partial class AboutWindow : Window
{
    /// <summary>The GitHub repository.</summary>
    private const string SourceUrl = "https://github.com/itstailormate/LeanSQL";

    public AboutWindow()
    {
        InitializeComponent();
        Theme.Attach(this);
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version is null ? "" : $"Version {version.Major}.{version.Minor}.{version.Build}";
        DataText.Text = DataLocation.Current.Folder;

        SourceLink.NavigateUri = new Uri(SourceUrl);
        SourceLink.ToolTip = SourceUrl;
    }

    private void SourceLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = e.Uri.AbsoluteUri, UseShellExecute = true });
        e.Handled = true;
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(DataLocation.Current.Folder);
        Process.Start(new ProcessStartInfo { FileName = DataLocation.Current.Folder, UseShellExecute = true });
    }
}
