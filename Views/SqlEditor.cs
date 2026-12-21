using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using LeanSQL.Services;
using LeanSQL.Views.Editing;

namespace LeanSQL.Views;

/// <summary>
/// Shared set-up for every SQL editor in the app (query tabs, the builder's SQL panels): options,
/// colours, the right-click menu (cut / copy / paste, comment, beautify), Ctrl+F find / replace and function help.
/// </summary>
public static class SqlEditor
{
    public static void Configure(TextEditor editor)
    {
        editor.Options.ConvertTabsToSpaces = true;
        editor.Options.IndentationSize = 4;
        editor.Options.EnableHyperlinks = false;
        editor.Options.EnableEmailHyperlinks = false;
        editor.Options.HighlightCurrentLine = !editor.IsReadOnly;
        editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        editor.TextArea.SelectionForeground = null;
        editor.TextArea.SelectionBorder = null;
        EditorMenu.Attach(editor);
        FindBar.Attach(editor);
        SignatureHelp.Attach(editor);
        ApplyTheme(editor);
    }

    /// <summary>The editor's colours are plain properties, not resources, so they're set again on every theme switch.</summary>
    public static void ApplyTheme(TextEditor editor)
    {
        editor.SyntaxHighlighting = Theme.SqlHighlighting;
        editor.TextArea.TextView.CurrentLineBackground = Theme.Brush("Lean.CurrentLineBrush");
        editor.TextArea.SelectionBrush = Theme.Brush("Lean.SelectionBrush");
        editor.TextArea.Caret.CaretBrush = Theme.Brush("Lean.CaretBrush");
    }
}
