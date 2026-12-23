using System.Diagnostics;
using System.IO;

namespace LeanSQL.Services;

/// <summary>
/// The user documentation: one HTML page in the app (Resources/Documentation.html). It opens in the default browser of the user and
/// needs no internet connection.
/// </summary>
public static class Documentation
{
    private const string Resource = "LeanSQL.Resources.Documentation.html";
    private const string RootTag = "<html lang=\"en\">";

    private static readonly string FilePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeanSQL", "Documentation.html");

    /// <summary>The page in a theme of the app. If the user changed the theme in the page before, the page uses that theme.</summary>
    public static string Page(ThemeKind theme)
    {
        using var reader = new StreamReader(typeof(Documentation).Assembly.GetManifestResourceStream(Resource)!);
        return reader.ReadToEnd().Replace(RootTag, RootTag.Replace(">", $" data-theme=\"{(theme == ThemeKind.Dark ? "dark" : "light")}\">"));
    }

    /// <summary>Writes the page to a file and opens it. The file is new each time, thus it always agrees with the version of the app.</summary>
    /// <exception cref="IOException">The app cannot write the file.</exception>
    /// <exception cref="UnauthorizedAccessException">The app cannot write the file.</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows cannot open an HTML file.</exception>
    public static void Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, Page(Theme.Current));
        Process.Start(new ProcessStartInfo { FileName = FilePath, UseShellExecute = true });
    }
}
