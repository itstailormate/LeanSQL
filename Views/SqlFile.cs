using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace LeanSQL.Views;

/// <summary>
/// The file of a tab, and its write time when the tab read or saved it. Each tab has its own time. Thus, two tabs with the same file do
/// not replace the changes of each other without a question.
/// </summary>
public sealed record SavedFile(string Path, DateTime? Written);

/// <summary>Opens and saves .sql files: the one Save / Save as flow that the two types of tab use.</summary>
public static class SqlFile
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    /// <summary>The code page of Windows (ANSI in Notepad). If Windows uses UTF-8 for all programs, there is none: then 1250.</summary>
    internal static Encoding WindowsCodePage { get; } =
        CodePagesEncodingProvider.Instance.GetEncoding(0) ?? CodePagesEncodingProvider.Instance.GetEncoding(1250)!;

    /// <summary>Reads a file. <c>CodePage</c> is null if the file is Unicode.</summary>
    public static (SavedFile File, string Text, Encoding? CodePage) Read(string path)
    {
        var written = WrittenAt(path); // before the read: a change during the read must give a question later
        var (text, codePage) = Decode(File.ReadAllBytes(path), WindowsCodePage);
        return (new SavedFile(path, written), text, codePage);
    }

    /// <summary>
    /// The text of a file. The byte order mark gives the encoding. Without a mark, the file is UTF-8 if all its bytes are correct UTF-8.
    /// If not, it is <paramref name="ansi"/>, and the result tells this. Pure.
    /// </summary>
    internal static (string Text, Encoding? CodePage) Decode(byte[] bytes, Encoding ansi)
    {
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), StrictUtf8, detectEncodingFromByteOrderMarks: true);
            return (reader.ReadToEnd(), null);
        }
        catch (DecoderFallbackException)
        {
            return (ansi.GetString(bytes), ansi);
        }
    }

    /// <summary>
    /// True if a save must ask first: the file is not the one that the tab read or saved. If one of the times is null, there is no file
    /// to replace, or the tab has none.
    /// </summary>
    internal static bool MustAsk(DateTime? known, DateTime? onDisk) => known != null && onDisk != null && known != onDisk;

    private static DateTime? WrittenAt(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;

    /// <summary>
    /// Writes <paramref name="text"/> (UTF-8 with BOM, the same as SSMS) to <paramref name="file"/>. It asks for a file first
    /// if there is no file, or if <paramref name="saveAs"/> is set. It also asks before it replaces a change from outside. Returns the
    /// saved file. Returns null if the user cancelled or the save failed (the app already showed the failure).
    /// </summary>
    /// <param name="title">The name on the tab. The dialog suggests it as the file name if there is no file.</param>
    public static SavedFile? Save(DependencyObject owner, SavedFile? file, string title, string text, bool saveAs)
    {
        var path = file?.Path;
        if (saveAs || path == null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "SQL files (*.sql)|*.sql|All files (*.*)|*.*",
                FileName = path != null ? Path.GetFileName(path) : NameFor(title)
            };
            if (dialog.ShowDialog() != true) return null;
            path = dialog.FileName; // the dialog asks before it replaces a file
        }
        else if (MustAsk(file?.Written, WrittenAt(path)) &&
                 !ThemedDialog.ConfirmKeeping(Window.GetWindow(owner), DialogKind.Warning, $"Replace {Path.GetFileName(path)}?",
                     "This file changed outside LeanSQL. If you replace it, that change is lost.", "Replace", "Cancel"))
            return null;

        try
        {
            File.WriteAllText(path, text, new UTF8Encoding(true));
            return new SavedFile(path, WrittenAt(path));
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
