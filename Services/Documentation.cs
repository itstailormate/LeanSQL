using System.Diagnostics;
using System.IO;

namespace LeanSQL.Services;

/// <summary>
/// The user documentation: one HTML file that opens in the default browser of the user and needs no internet connection. In the app,
/// it is a shell (style, contents, search) and one file for each page, in Resources/Documentation.
/// </summary>
public static class Documentation
{
    private const string Shell = "LeanSQL.Resources.Documentation.Shell.html";
    private const string PageFolder = "LeanSQL.Resources.Documentation.Pages.";
    private const string PagesMark = "<!--PAGES-->";
    private const string RootTag = "<html lang=\"en\">";

    private static readonly string FilePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeanSQL", "Documentation.html");

    /// <summary>
    /// The full HTML in a theme of the app. The switch in the page changes the theme only for the open browser tab.
    /// </summary>
    /// <param name="section">The id of the section where it opens. Null: the first page.</param>
    public static string Html(ThemeKind theme, string? section = null)
    {
        var pages = typeof(Documentation).Assembly.GetManifestResourceNames().Where(n => n.StartsWith(PageFolder, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Select(Read);
        var start = section == null ? "" : $" data-start=\"{section}\""; // Windows opens a file, thus the address cannot have a #section
        var root = RootTag.Replace(">", $" data-theme=\"{(theme == ThemeKind.Dark ? "dark" : "light")}\"{start}>");
        return Read(Shell).Replace(PagesMark, string.Concat(pages)).Replace(RootTag, root);
    }

    private static string Read(string resource)
    {
        using var reader = new StreamReader(typeof(Documentation).Assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd();
    }

    /// <summary>Deletes the file. The next <see cref="Open"/> writes it again.</summary>
    public static void Delete()
    {
        if (File.Exists(FilePath)) File.Delete(FilePath);
    }

    /// <summary>Writes the HTML to a file and opens it. The file is new each time, thus it always agrees with the version of the app.</summary>
    /// <exception cref="IOException">The app cannot write the file.</exception>
    /// <exception cref="UnauthorizedAccessException">The app cannot write the file.</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows cannot open an HTML file.</exception>
    public static void Open(string? section = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, Html(Theme.Current, section));
        Process.Start(new ProcessStartInfo { FileName = FilePath, UseShellExecute = true });
    }
}
