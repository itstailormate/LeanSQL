using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace LeanSQL.Views;

/// <summary>Saving a tab's SQL to a .sql file: the one Save / Save as flow both kinds of tab use.</summary>
public static class SqlFile
{
    /// <summary>
    /// Writes <paramref name="text"/> (UTF-8 with BOM, like SSMS) to <paramref name="path"/>, asking for a file first
    /// when there is none yet or <paramref name="saveAs"/> is set. Returns the path saved to; null if cancelled or failed
    /// (a failure has already been shown).
    /// </summary>
    public static string? Save(DependencyObject owner, string? path, string defaultName, string text, bool saveAs)
    {
        if (saveAs || path == null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "SQL files (*.sql)|*.sql|All files (*.*)|*.*",
                FileName = path != null ? Path.GetFileName(path) : defaultName + ".sql"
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
}
