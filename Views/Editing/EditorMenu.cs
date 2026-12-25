using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

using LeanSQL.Services;

namespace LeanSQL.Views.Editing;

/// <summary>
/// The right-click menu of the SQL editor: Cut / Copy / Paste, Comment out (puts the selection in
/// /* … */), Remove comment, Beautify and Find / Replace. Read-only editors get only Copy and Find.
/// </summary>
public static class EditorMenu
{
    public static void Attach(TextEditor editor)
    {
        var menu = new ContextMenu();
        editor.ContextMenu = menu;
        editor.ContextMenuOpening += (_, _) => Fill(editor, menu);
        editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (editor.IsReadOnly) return;
            if (KeyBindings.Matches(AppCommand.CommentOut, e)) { if (editor.SelectionLength > 0) CommentOut(editor); }
            else if (KeyBindings.Matches(AppCommand.RemoveComment, e)) { if (FindComment(editor) is { } comment) RemoveComment(editor, comment); }
            else if (KeyBindings.Matches(AppCommand.Beautify, e)) { if (editor.SelectionLength > 0) Beautify(editor); }
            else return;
            e.Handled = true;
        };
    }

    private static void Fill(TextEditor editor, ContextMenu menu)
    {
        menu.Items.Clear();
        var selection = editor.SelectionLength > 0;
        var writable = !editor.IsReadOnly;

        MenuItem Add(string header, string? gesture, bool enabled, Action action)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        void Command(string header, string gesture, ICommand command, bool enabled) =>
            menu.Items.Add(new MenuItem { Header = header, InputGestureText = gesture, Command = command, CommandTarget = editor.TextArea, IsEnabled = enabled });

        if (writable) Command("Cut", "Ctrl+X", ApplicationCommands.Cut, selection);
        Command("Copy", "Ctrl+C", ApplicationCommands.Copy, selection);
        if (writable) Command("Paste", "Ctrl+V", ApplicationCommands.Paste, Clipboard.ContainsText());

        if (writable)
        {
            menu.Items.Add(new Separator());
            Add("Comment out", KeyBindings.Text(AppCommand.CommentOut), selection, () => CommentOut(editor));
            if (FindComment(editor) is { } comment) Add("Remove comment", KeyBindings.Text(AppCommand.RemoveComment), true, () => RemoveComment(editor, comment));
            Add("Beautify", KeyBindings.Text(AppCommand.Beautify), selection, () => Beautify(editor));
        }

        menu.Items.Add(new Separator());
        Add("Find…", KeyBindings.Text(AppCommand.Find), true, () => FindBar.Open(editor, replace: false));
        if (writable) Add("Replace…", KeyBindings.Text(AppCommand.Replace), true, () => FindBar.Open(editor, replace: true));
    }

    // ───────────────────────────── comments ─────────────────────────────

    /// <summary>Puts the selection, from its first character to its last character, in /* … */ (T-SQL permits nested comments).</summary>
    private static void CommentOut(TextEditor editor)
    {
        var start = editor.SelectionStart;
        var text = editor.SelectedText;
        editor.Document.Replace(start, text.Length, "/*" + text + "*/");
        editor.Select(start, text.Length + 4);
    }

    /// <summary>The text that "Remove comment" removes: a /* … */ pair, or the -- at the start of the selected lines.</summary>
    private abstract record Comment;
    private sealed record BlockComment(int Open, int Close) : Comment;
    private sealed record LineComments(int FirstLine, int LastLine) : Comment;

    private static Comment? FindComment(TextEditor editor)
    {
        var doc = editor.Document;
        var start = editor.SelectionStart;
        var end = start + editor.SelectionLength;

        // The selection is a /* … */ comment (spaces around it are permitted).
        var selected = editor.SelectedText;
        var trimmed = selected.Trim();
        if (trimmed.Length >= 4 && trimmed.StartsWith("/*") && trimmed.EndsWith("*/"))
        {
            var open = start + selected.IndexOf("/*", StringComparison.Ordinal);
            var close = start + selected.LastIndexOf("*/", StringComparison.Ordinal);
            return new BlockComment(open, close);
        }

        // The selection (or the caret) is in a /* … */ comment.
        var text = doc.Text;
        var before = text[..start];
        var opening = before.LastIndexOf("/*", StringComparison.Ordinal);
        if (opening >= 0 && opening > before.LastIndexOf("*/", StringComparison.Ordinal))
        {
            var closing = text.IndexOf("*/", Math.Max(end, opening + 2), StringComparison.Ordinal);
            if (closing >= 0) return new BlockComment(opening, closing);
        }

        // Each selected line that is not empty starts with --.
        var first = doc.GetLineByOffset(start).LineNumber;
        var last = doc.GetLineByOffset(Math.Max(start, end - (selected.EndsWith('\n') ? 1 : 0))).LineNumber;
        var lines = Enumerable.Range(first, last - first + 1).Select(n => doc.GetText(doc.GetLineByNumber(n))).ToList();
        return lines.Any(l => l.Trim().Length > 0) && lines.All(l => l.Trim().Length == 0 || l.TrimStart().StartsWith("--"))
            ? new LineComments(first, last)
            : null;
    }

    private static void RemoveComment(TextEditor editor, Comment comment)
    {
        var doc = editor.Document;
        doc.BeginUpdate(); // one undo step
        try
        {
            switch (comment)
            {
                case BlockComment block:
                    doc.Remove(block.Close, 2);
                    doc.Remove(block.Open, 2);
                    break;
                case LineComments lines:
                    for (var n = lines.LastLine; n >= lines.FirstLine; n--)
                    {
                        var line = doc.GetLineByNumber(n);
                        var text = doc.GetText(line);
                        var at = text.IndexOf("--", StringComparison.Ordinal);
                        if (at < 0) continue;
                        var length = at + 2 < text.Length && text[at + 2] == ' ' ? 3 : 2;
                        doc.Remove(line.Offset + at, length);
                    }
                    break;
            }
        }
        finally
        {
            doc.EndUpdate();
        }
    }

    // ───────────────────────────── beautify ─────────────────────────────

    private static void Beautify(TextEditor editor)
    {
        var start = editor.SelectionStart;
        var text = editor.SelectedText;
        var firstWord = start + text.Length - text.TrimStart().Length; // the selection can start with empty lines
        var line = editor.Document.GetLineByOffset(firstWord);
        var lineText = editor.Document.GetText(line);
        var indent = lineText[..(lineText.Length - lineText.TrimStart().Length)];

        string formatted;
        try
        {
            formatted = SqlBeautifier.Format(text, indent);
        }
        catch (FormatException ex)
        {
            ThemedDialog.Notify(Window.GetWindow(editor), DialogKind.Warning, "Can't beautify this", ex.Message);
            return;
        }
        editor.Document.Replace(start, text.Length, formatted);
        editor.Select(start, formatted.Length);
    }
}
