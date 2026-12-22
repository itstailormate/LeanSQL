using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LeanSQL.Explorer;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Views.Organizer;

// Drag and drop in the Table Organizer. OrganizerDrop.Plan contains the rules (what goes where). This file only finds
// the row below the mouse, draws the plan (a line above / below a row, or a highlighted folder) and does it.
//   In: tables and table columns from the Servers view.  Inside: folders and tables move or change their sequence.
//   Out: a single table of a connected server also holds its explorer node, for Visual Query and the editor.
public partial class OrganizerPanel
{
    private Point? _press;
    private OrganizerItem? _pressItem;
    private OrganizerItem? _dropRow;

    private void Tree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = VisualTree.ItemAt<OrganizerItem>(e.OriginalSource);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && item is TableItem table)
        {
            _picked.CtrlClick(table.Table, (Tree.SelectedItem as TableItem)?.Table);
            e.Handled = true;
            _press = null;
            return;
        }
        if (item is not TableItem { IsPicked: true }) _picked.Clear(); // a push on a selected table keeps the selection, so that you can drag all selected tables
        _press = e.GetPosition(Tree);
        _pressItem = item;
    }

    private void Tree_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // A plain click (no drag) on a selected table goes back to a single selection.
        if (_press != null && (Keyboard.Modifiers & ModifierKeys.Control) == 0) _picked.Clear();
        _press = null;
    }

    private void Tree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_press is not { } start || _pressItem is not { } item || e.LeftButton != MouseButtonState.Pressed) return;
        var moved = e.GetPosition(Tree) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _press = null;

        DragSource drag = item switch
        {
            FolderItem f => new DragSource.FolderDrag(f.Folder),
            TableItem { IsPicked: true } when _picked.Items.Count > 1 => new DragSource.TablesDrag(PickedTables()),
            TableItem t => new DragSource.TablesDrag(new[] { t.InFolder }),
            _ => throw new InvalidOperationException("Unknown organizer row.")
        };
        var data = new DataObject();
        data.SetData(typeof(DragSource), drag);
        if (drag is DragSource.TablesDrag { Tables.Count: 1 } one && _host?.NodeFor(one.Tables[0].Table) is { } node)
            data.SetData(typeof(ExplorerNode), node);

        if (drag is DragSource.FolderDrag nested && _store?.ParentOf(nested.Folder) != null) TopLevelDrop.Visibility = Visibility.Visible;
        try
        {
            DragDrop.DoDragDrop(Tree, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            TopLevelDrop.Visibility = Visibility.Collapsed;
            TopLevelDrop.Background = Brushes.Transparent;
            Show(DropPlan.Nothing);
        }
    }

    private void Tree_DragOver(object sender, DragEventArgs e) => Hover(e, PlanAt(e));
    private void Tree_DragLeave(object sender, DragEventArgs e) => Show(DropPlan.Nothing);
    private void Tree_Drop(object sender, DragEventArgs e) => DropHere(e, PlanAt(e));

    // The strip at the bottom: if you drop a nested folder there, it goes back to the top level.
    private void TopLevelDrop_DragEnter(object sender, DragEventArgs e) => TopLevelDrop.SetResourceReference(Border.BackgroundProperty, "Lean.SelectionBrush");
    private void TopLevelDrop_DragLeave(object sender, DragEventArgs e) => TopLevelDrop.Background = Brushes.Transparent;
    private void TopLevelDrop_DragOver(object sender, DragEventArgs e) => Hover(e, PlanOverEmptySpace(e));
    private void TopLevelDrop_Drop(object sender, DragEventArgs e) => DropHere(e, PlanOverEmptySpace(e));

    private void Hover(DragEventArgs e, DropPlan plan)
    {
        e.Effects = plan.Action switch
        {
            null => DragDropEffects.None,
            DropAction.AddTable => DragDropEffects.Copy,
            _ => DragDropEffects.Move
        };
        Show(plan);
        e.Handled = true;
    }

    private void DropHere(DragEventArgs e, DropPlan plan)
    {
        e.Handled = true;
        Show(DropPlan.Nothing);
        if (plan.Action != null) Execute(plan.Action);
    }

    /// <summary>The result of a drop at the mouse position.</summary>
    private DropPlan PlanAt(DragEventArgs e)
    {
        if (_store == null || SourceOf(e) is not { } source) return DropPlan.Nothing;
        var (row, zone) = RowAt(e);
        return OrganizerDrop.Plan(_store, source, row, zone);
    }

    private DropPlan PlanOverEmptySpace(DragEventArgs e) =>
        _store != null && SourceOf(e) is { } source ? OrganizerDrop.Plan(_store, source, null, DropZone.None) : DropPlan.Nothing;

    /// <summary>An organizer drag, or a table / table column from the Servers view.</summary>
    private static DragSource? SourceOf(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(DragSource))) return e.Data.GetData(typeof(DragSource)) as DragSource;
        return e.Data.GetDataPresent(typeof(ExplorerNode)) && e.Data.GetData(typeof(ExplorerNode)) is ExplorerNode node &&
               OrganizerRules.FromExplorer(node) is { } dropped
            ? new DragSource.ServersDrag(dropped)
            : null;
    }

    /// <summary>The row below the mouse, and the part of it (top or bottom edge, or the middle of a folder).</summary>
    private static (DropRow? Row, DropZone Zone) RowAt(DragEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null;
             d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement { Tag: "Row", DataContext: OrganizerItem item } row)
                return (RowOf(item), DropZones.For(item is FolderItem, e.GetPosition(row).Y, row.ActualHeight));
            if (d is TreeViewItem) break; // in the indent or expander of a row: not on a part of the row
        }
        return VisualTree.ItemAt<OrganizerItem>(e.OriginalSource) switch
        {
            FolderItem f => (RowOf(f), DropZone.Into),
            TableItem t => (RowOf(t), DropZone.After),
            _ => (null, DropZone.None)
        };
    }

    private static DropRow RowOf(OrganizerItem item) => item switch
    {
        TableItem t => new DropRow(t.Folder, t.Table),
        FolderItem f => new DropRow(f.Folder, null),
        _ => throw new InvalidOperationException("Unknown organizer row.")
    };

    /// <summary>Draws the plan: a line above or below its row, or a highlight on a folder for "into".</summary>
    private void Show(DropPlan plan)
    {
        OrganizerItem? row = plan.Row switch
        {
            null => null,
            { Table: { } table } => _tableRows.GetValueOrDefault(table),
            { Folder: var folder } => _folderRows.GetValueOrDefault(folder)
        };
        if (plan.Action == null) row = null;
        if (_dropRow != null && !ReferenceEquals(_dropRow, row)) _dropRow.DropZone = DropZone.None;
        _dropRow = row;
        if (row != null) row.DropZone = plan.Zone;
    }

    private void Execute(DropAction action)
    {
        if (_store is not { } store) return;
        switch (action)
        {
            case DropAction.MoveFolder { Ask: true } move:
                // The app asks after the drag ends (a dialog in a drop stops the drag). If the user confirms, the app moves the item.
                Dispatcher.InvokeAsync(() =>
                {
                    var into = move.Parent!;
                    if (!ThemedDialog.Confirm(Owner, DialogKind.Question, $"Move {move.Folder.Name} into {into.Name}?",
                            $"{move.Folder.Name} and everything in it will be inside {into.Name}.", "Move"))
                        return;
                    _expanded.Add(into.Id);
                    store.MoveFolder(move.Folder, into, move.Index);
                });
                break;
            case DropAction.MoveFolder move:
                store.MoveFolder(move.Folder, move.Parent, move.Index);
                break;
            case DropAction.MoveTables move:
                _expanded.Add(move.To.Id);
                store.MoveTables(move.Tables, move.To, move.Index);
                break;
            case DropAction.AddTable add:
                _expanded.Add(add.To.Id);
                store.AddTables(add.To, new[] { add.Dropped });
                break;
        }
    }
}
