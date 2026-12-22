using System.Windows;
using ICSharpCode.AvalonEdit;
using LeanSQL.Explorer;
using LeanSQL.Services;

namespace LeanSQL.Views.Editing;

/// <summary>
/// If you drag tables, views and columns from the object explorer (Servers or Table Organizer) onto a query editor,
/// the editor inserts their name at the drop position. Other drops (text, files) keep the usual AvalonEdit behaviour.
/// </summary>
public static class EditorDrop
{
    public static void Attach(TextEditor editor)
    {
        editor.TextArea.AllowDrop = true;
        editor.TextArea.PreviewDragOver += (_, e) =>
        {
            if (Dragged(e) is not { } node || TextFor(node) == null) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        editor.TextArea.PreviewDrop += (_, e) =>
        {
            if (Dragged(e) is not { } node || TextFor(node) is not { } text) return;
            e.Handled = true;
            var offset = editor.GetPositionFromPoint(e.GetPosition(editor)) is { } pos
                ? editor.Document.GetOffset(pos.Location)
                : editor.Document.TextLength;
            editor.Document.Insert(offset, text);
            editor.CaretOffset = offset + text.Length;
            editor.Focus();
        };
    }

    /// <summary>
    /// The text that a drop inserts: [schema].[table] for a table or view, [column] for a column. For other items,
    /// nothing.
    /// </summary>
    public static string? TextFor(ExplorerNode node) => node.Kind switch
    {
        NodeKind.Table or NodeKind.View => node.QualifiedName,
        NodeKind.Column => Metadata.Quote(node.Name),
        _ => null
    };

    private static ExplorerNode? Dragged(DragEventArgs e) =>
        e.Data.GetDataPresent(typeof(ExplorerNode)) ? e.Data.GetData(typeof(ExplorerNode)) as ExplorerNode : null;
}
