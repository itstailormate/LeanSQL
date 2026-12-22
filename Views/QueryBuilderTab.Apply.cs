using System.Windows;
using System.Windows.Controls;
using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Views.Builder;

namespace LeanSQL.Views;

/// <summary>
/// CROSS APPLY and OUTER APPLY on the canvas: add and edit a call, and use a subselect as an APPLY or as a joined source.
/// </summary>
public partial class QueryBuilderTab
{
    /// <summary>"+ Apply": a new function call in the block on the canvas.</summary>
    private void AddApply()
    {
        var block = _block;
        if (ApplyDialog.Show(Window.GetWindow(this), Session, Database, block, existing: null).Edit is not { } edit) return;
        var spot = NextFreeSpot(block);
        block.AddApply(edit.Kind, edit.Call, edit.Columns, spot.X, spot.Y);
    }

    /// <summary>A click on an APPLY line, or a double-click on the box of a call. For a subselect: the "Use as" menu.</summary>
    private void EditApply(BuilderTable table)
    {
        var block = _block;
        if (table.Call == null)
        {
            var menu = new ContextMenu { PlacementTarget = Surface, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            TableBox.AddUseAs(menu, table, kind => UseAs(block, table, kind));
            menu.IsOpen = true;
            return;
        }

        var (edit, remove) = ApplyDialog.Show(Window.GetWindow(this), Session, Database, block, table);
        if (remove) Note(_query.RemoveSource(block, table));
        if (edit == null) return;
        _notice = BuilderNotes.Changed(_query.UpdateApply(block, table, edit.Kind, edit.Call, edit.Columns), table.Alias);
        ForgetBox(table);
    }

    /// <summary>A subselect as a joined source, or with CROSS APPLY or OUTER APPLY.</summary>
    private void UseAs(QueryBlock block, BuilderTable subselect, ApplyKind kind)
    {
        if (kind == subselect.Apply) return;
        if (subselect.Apply == ApplyKind.None && !CanBecomeApply(block, subselect, kind)) return;
        if (kind == ApplyKind.None && !CanBecomeSource(block, subselect)) return;
        block.SetApply(subselect, kind);
        ForgetBox(subselect);
    }

    /// <summary>An APPLY needs a source before it, and it loses its joins. Asks the user first.</summary>
    private bool CanBecomeApply(QueryBlock block, BuilderTable subselect, ApplyKind kind)
    {
        var owner = Window.GetWindow(this);
        if (!block.Tables.Any(t => t != subselect && t.Apply == ApplyKind.None))
        {
            ThemedDialog.Notify(owner, DialogKind.Info, "An APPLY needs another source",
                "It runs once for every row of the sources before it. Add a table or a CTE first.");
            return false;
        }
        var joins = block.Joins.Count(j => j.Touches(subselect));
        return joins == 0 ||
               ThemedDialog.Confirm(owner, DialogKind.Question, $"Use {subselect.Alias} with {SqlGenerator.ApplyText(kind)}?",
                   $"An APPLY has no ON, so its {(joins == 1 ? "join is" : $"{joins} joins are")} removed. " +
                   "Filter inside the subselect instead, for example with = and the outer column.", "Remove and change", "Keep");
    }

    /// <summary>A joined source cannot use the other sources. If the subselect uses one, asks the user first.</summary>
    private bool CanBecomeSource(QueryBlock block, BuilderTable subselect)
    {
        var sql = SqlGenerator.Block(_query, subselect.Block!);
        var outer = block.Tables.Where(t => t != subselect && AliasUse.Uses(sql, t.Alias)).Select(t => t.Alias).ToList();
        return outer.Count == 0 ||
               ThemedDialog.Confirm(Window.GetWindow(this), DialogKind.Warning, $"Use {subselect.Alias} as a joined source?",
                   $"Its SQL uses {string.Join(", ", outer)}, and only an APPLY can do that. The query fails until you change it.",
                   "Change anyway", "Keep");
    }

    /// <summary>The next redraw tells the user what went with a source, and what still uses it.</summary>
    private void Note(SourceRemoval removal) =>
        _notice = BuilderNotes.Join(BuilderNotes.Removed(removal), BuilderNotes.StillUsed(_query, removal));

    /// <summary>The next redraw makes the box again, because its name or its menu changed.</summary>
    private void ForgetBox(BuilderTable table)
    {
        if (!_boxes.Remove(table, out var box)) return;
        Surface.Children.Remove(box);
    }
}
