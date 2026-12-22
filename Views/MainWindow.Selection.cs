using System.Windows.Controls;
using System.Windows.Input;
using LeanSQL.Explorer;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Views;

/// <summary>
/// More than one table of one database, selected with Ctrl+click in the Servers view. A right-click then adds all of them
/// to Visual Query or to a Table Organizer folder. A plain click goes back to a single selection.
/// </summary>
public partial class MainWindow
{
    private readonly PickSet<ExplorerNode> _picked = new(
        (node, on) => node.IsMultiSelected = on,
        together: (a, b) => a.Session == b.Session && string.Equals(a.Database, b.Database, StringComparison.OrdinalIgnoreCase));

    /// <returns>True if the click was a Ctrl+click on a table (the click toggles that table and is handled).</returns>
    private bool PickWithCtrl(MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            _picked.Clear();
            return false;
        }
        if (VisualTree.ItemAt<ExplorerNode>(e.OriginalSource) is not { Kind: NodeKind.Table } node) return false;
        _picked.CtrlClick(node, SelectedNode is { Kind: NodeKind.Table } current ? current : null);
        return true;
    }

    /// <summary>The right-click menu for the selected tables, if the right-clicked table is one of them.</summary>
    private bool FillPickedMenu(ContextMenu menu, ExplorerNode node)
    {
        if (!_picked.Contains(node) || _picked.Items.Count < 2) return false;
        var tables = _picked.Items.ToList();

        var builder = new MenuItem { Header = $"Add {tables.Count} tables to Visual Query" };
        builder.Click += (_, _) => Surface(AddToVisualQueryAsync(tables));
        menu.Items.Add(builder);

        var items = tables.Select(OrganizerRules.FromExplorer).OfType<DroppedTable>().ToList();
        menu.Items.Add(AddToOrganizerMenu(items, $"Add {tables.Count} tables to Table Organizer"));
        return true;
    }
}
