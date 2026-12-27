using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace LeanSQL.Views;

/// <summary>Saves an export to a file that the user selects: CSV files, pictures and plans.</summary>
internal static class FileExport
{
    /// <summary>
    /// Asks for the save location (<paramref name="filter"/> gives the file types of the dialog) and writes there with
    /// a wait cursor. If the write fails for any reason, the method shows a warning with the heading
    /// <paramref name="failed"/>. It does not throw an exception.
    /// </summary>
    public static void Save(DependencyObject from, string filter, string fileName, string failed, Action<string> write)
    {
        var owner = Window.GetWindow(from);
        var dlg = new SaveFileDialog { Filter = filter, FileName = fileName };
        if ((owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog()) != true) return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            write(dlg.FileName);
        }
        catch (Exception ex)
        {
            // Show all failures (file, bitmap, encoder). Never let them go out on the UI thread.
            ThemedDialog.Notify(owner, DialogKind.Warning, failed, ex.Message);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    /// <summary>A CSV in UTF-8 with a BOM. Thus, Excel reads accents correctly. <paramref name="write"/> gets the separator of the settings.</summary>
    public static void SaveCsv(DependencyObject from, string fileName, Action<TextWriter, char> write) =>
        Save(from, "CSV file (*.csv)|*.csv", fileName, "Couldn't export the CSV", path =>
        {
            using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
            write(writer, App.Settings.CsvSeparator);
        });

    /// <summary>A version of <paramref name="name"/> (for example, a database name) that is safe in a file name.</summary>
    public static string SafeName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
