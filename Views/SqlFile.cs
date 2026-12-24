using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace LeanSQL.Views;

/// <summary>Saves the SQL of a tab to a .sql file: the one Save / Save as flow that the two types of tab use.</summary>
public static class SqlFile
{
    /// <summary>
    /// Writes <paramref name="text"/> (UTF-8 with BOM, the same as SSMS) to <paramref name="path"/>. It asks for a file first
    /// if there is no file, or if <paramref name="saveAs"/> is set. Returns the path of the saved file. Returns null if
    /// the user cancelled or the save failed
    /// (the app already showed the failure).
    /// </summary>
    /// <param name="title">The name on the tab. The dialog suggests it as the file name if there is no file.</param>
    public static string? Save(DependencyObject owner, string? path, string title, string text, bool saveAs)
    {
        if (saveAs || path == null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "SQL files (*.sql)|*.sql|All files (*.*)|*.*",
                FileName = path != null ? Path.GetFileName(path) : NameFor(title)
            };
            if (dialog.ShowDialog() != true) return null;
            path = dialog.FileName;
        }

        try
        {
            File.WriteAllText(path, text, new UTF8Encoding(true));
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThemedDialog.Notify(Window.GetWindow(owner), DialogKind.Warning, $"Couldn't save {Path.GetFileName(path)}", ex.Message);
            return null;
        }
    }

    /// <summary>The file name for a tab. The name on a tab can have characters that a file name cannot have.</summary>
    internal static string NameFor(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat(title.Select(c => invalid.Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        return name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ? name : name + ".sql";
    }
}
