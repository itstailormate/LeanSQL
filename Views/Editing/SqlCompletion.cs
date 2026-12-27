using System.Windows;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using LeanSQL.Services;

namespace LeanSQL.Views.Editing;

/// <summary>
/// Autocomplete in the editor of a query tab. The list opens one time for each word: after the second letter of the word, immediately
/// after "alias." (the columns of that table) or "schema." (the tables of that schema), or with its shortcut (Ctrl+Space). Then it
/// filters while you type, and it closes at a space or a punctuation mark. Esc closes it for the remaining part of the word.
/// ↑ ↓ PgUp PgDn move the selection. Tab or Enter inserts the entry, but Enter after a complete word makes a new line.
/// A function gets its brackets, with the caret between them.
/// </summary>
public sealed class SqlCompletion
{
    private readonly TextEditor _editor;
    private readonly ServerSession _session;
    private readonly Func<string> _database;
    private readonly CompletionPopup _popup;
    private Window? _window; // the window of the editor, while the editor shows

    private List<CompletionEntry>? _entries; // the entries of the open list, before the filter
    private string? _typed;                 // the typed part at the latest filter
    private int _start = -1;                // the start position of the word that the list completes. -1 if the list is closed.
    private int _dismissedStart = -1;       // the word whose list the user closed with Esc
    private int _request;                   // the latest open: the app discards an older, slower catalog load

    public SqlCompletion(TextEditor editor, ServerSession session, Func<string> database)
    {
        _editor = editor;
        _session = session;
        _database = database;
        var area = editor.TextArea;
        _popup = new CompletionPopup(area.TextView, editor.FontFamily, editor.FontSize * 0.95);
        _popup.Chosen += (_, entry) => Insert(entry);

        area.TextEntered += OnTextEntered;
        area.PreviewKeyDown += OnPreviewKeyDown;
        area.Caret.PositionChanged += (_, _) => Refilter();
        area.LostKeyboardFocus += (_, _) => Close();
        area.TextView.ScrollOffsetChanged += (_, _) => Refilter();
        editor.Loaded += (_, _) => Follow(Window.GetWindow(editor));
        editor.Unloaded += (_, _) => Follow(null); // if not, the window keeps each closed tab in memory
        CompletionSource.Preload(session, database());
    }

    /// <summary>The list closes when a different window gets the focus. WPF loads the editor again at each change of tab.</summary>
    private void Follow(Window? window)
    {
        if (_window != null) _window.Deactivated -= OnWindowDeactivated;
        _window = window;
        if (_window != null) _window.Deactivated += OnWindowDeactivated;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => Close();

    // ───────────────────────────── opening ─────────────────────────────

    private void OnTextEntered(object? sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length != 1 || !App.Settings.Autocomplete) return; // off in Settings: only its shortcut opens it
        var ch = e.Text[0];
        if (!IsWordChar(ch)) _dismissedStart = -1; // that word is complete
        if (ch == '.')
        {
            Close();
            _ = OpenAsync(force: false);
        }
        else if (_start < 0 && IsWordChar(ch) && WordStart(_editor.CaretOffset) is var start
                 && _editor.CaretOffset - start == 2 && start != _dismissedStart)
            _ = OpenAsync(force: false);
    }

    private async Task OpenAsync(bool force)
    {
        var doc = _editor.Document;
        var caret = _editor.CaretOffset;
        if (!force && InStringOrComment(doc, caret)) return;

        var start = WordStart(caret);
        var qualifier = start > 0 && doc.GetCharAt(start - 1) == '.' ? QualifierBefore(doc, start - 1) : null;
        if (!force && qualifier == null && caret - start < 2) return;

        var request = ++_request;
        _start = start;
        // A scan of the script for tables, aliases and CTEs uses regex on the full text. Thus, do it on a different
        // thread, not on the UI thread.
        var text = doc.Text;
        var database = _database();
        var entries = await Task.Run(() => CompletionSource.EntriesAsync(_session, database, text, qualifier));
        if (request != _request || _start != start) return; // closed or opened again during the scan
        _entries = entries;
        Refilter();
    }

    // ───────────────────────────── while open ─────────────────────────────

    /// <summary>Filters by the typed part of the word. Closes when the caret goes out of the word.</summary>
    private void Refilter()
    {
        if (_start < 0) return;
        var doc = _editor.Document;
        var caret = _editor.CaretOffset;
        if (caret < _start || caret > doc.TextLength || doc.GetText(_start, caret - _start).Any(c => !IsWordChar(c)))
        {
            Close();
            return;
        }
        if (_entries == null) return; // the load continues

        var typed = doc.GetText(_start, caret - _start).TrimStart('[');
        var matches = CompletionSource.Filter(_entries, typed);
        // A complete word gets the selection, but only after a change of the text: a scroll keeps the choice of the arrow keys.
        var complete = typed == _typed ? null : matches.FirstOrDefault(m => m.Text.Equals(typed, StringComparison.OrdinalIgnoreCase));
        _typed = typed;
        var view = _editor.TextArea.TextView;
        view.EnsureVisualLines();
        var corner = view.GetVisualPosition(new TextViewPosition(doc.GetLocation(_start)), VisualYPosition.LineBottom) - view.ScrollOffset;
        if (matches.Count == 0 || corner.Y < 0 || corner.Y > view.ActualHeight) _popup.Hide();
        else _popup.Show(matches, corner, complete);
    }

    private void Close()
    {
        _start = -1;
        _entries = null;
        _typed = null;
        _request++;
        _popup.Hide();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (KeyBindings.Matches(AppCommand.Autocomplete, e))
        {
            e.Handled = true;
            if (_start < 0) _ = OpenAsync(force: true);
            return;
        }
        if (!_popup.IsOpen) return;

        switch (e.Key)
        {
            case Key.Down: _popup.Move(+1); break;
            case Key.Up: _popup.Move(-1); break;
            case Key.PageDown: _popup.Move(+12); break;
            case Key.PageUp: _popup.Move(-12); break;
            case Key.Enter when Keyboard.Modifiers == ModifierKeys.None && _popup.Selected is { } same && WordIsComplete(same):
                Close();
                return; // the editor makes the new line
            case Key.Tab or Key.Enter when Keyboard.Modifiers == ModifierKeys.None && _popup.Selected is { } entry:
                Insert(entry);
                break;
            case Key.Escape:
                _dismissedStart = _start;
                Close();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private bool WordIsComplete(CompletionEntry selected)
    {
        var doc = _editor.Document;
        var caret = _editor.CaretOffset;
        return CompletionSource.EnterMakesNewLine(selected, doc.GetText(_start, caret - _start),
            letterFollows: caret < doc.TextLength && IsWordChar(doc.GetCharAt(caret)));
    }

    /// <summary>
    /// Replaces the word with the entry. A function gets its brackets, with the caret between them (after
    /// them if the function has no arguments). But if a bracket already follows, the method adds no brackets.
    /// </summary>
    private void Insert(CompletionEntry entry)
    {
        var doc = _editor.Document;
        var start = _start;
        var end = _editor.CaretOffset;
        while (end < doc.TextLength && IsWordChar(doc.GetCharAt(end))) end++; // the remaining part of the word, if the user edits in the middle of it
        Close();
        if (start < 0 || end < start) return;

        var text = entry.Text;
        var caretAfter = text.Length;
        if (entry.Kind == EntryKind.Function && (end >= doc.TextLength || doc.GetCharAt(end) != '('))
        {
            var takesArguments = entry.Function is not { Parameters.Count: 0 };
            text += "()";
            caretAfter = takesArguments ? text.Length - 1 : text.Length;
        }
        doc.Replace(start, end - start, text);
        _editor.CaretOffset = start + caretAfter;
    }

    // ───────────────────────────── text helpers ─────────────────────────────

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '#' or '@' or '$';

    private int WordStart(int caret)
    {
        var doc = _editor.Document;
        var start = caret;
        while (start > 0 && IsWordChar(doc.GetCharAt(start - 1))) start--;
        return start;
    }

    /// <summary>The name before a dot: o in "o.", dbo in "dbo.", [My Alias] in "[My Alias].".</summary>
    private static string? QualifierBefore(TextDocument doc, int dot)
    {
        var end = dot;
        if (end > 0 && doc.GetCharAt(end - 1) == ']')
        {
            var open = doc.Text.LastIndexOf('[', end - 1);
            return open < 0 ? null : doc.GetText(open + 1, end - open - 2);
        }
        var start = end;
        while (start > 0 && IsWordChar(doc.GetCharAt(start - 1))) start--;
        return start == end ? null : doc.GetText(start, end - start);
    }

    /// <summary>A quick check that the caret is not in a -- comment or in a 'string' on its line.</summary>
    private static bool InStringOrComment(TextDocument doc, int caret)
    {
        var line = doc.GetLineByOffset(caret);
        var before = doc.GetText(line.Offset, caret - line.Offset);
        var quotes = 0;
        for (var i = 0; i < before.Length; i++)
        {
            if (before[i] == '\'') quotes++;
            else if (quotes % 2 == 0 && before[i] == '-' && i + 1 < before.Length && before[i + 1] == '-') return true;
        }
        return quotes % 2 == 1;
    }
}
