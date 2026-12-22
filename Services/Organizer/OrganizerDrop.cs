namespace LeanSQL.Services.Organizer;

/// <summary>The part of a row that a drag is over.</summary>
public enum DropZone { None, Before, Into, After }

public static class DropZones
{
    /// <summary>The top and bottom edges put the item above or below a row. The middle of a folder drops the item into it.</summary>
    public static DropZone For(bool isFolder, double y, double rowHeight)
    {
        if (!isFolder) return y < rowHeight / 2 ? DropZone.Before : DropZone.After;
        if (y < rowHeight * 0.25) return DropZone.Before;
        return y > rowHeight * 0.75 ? DropZone.After : DropZone.Into;
    }
}

/// <summary>A row of the organizer: a folder, or (with <paramref name="Table"/>) one of the tables of that folder.</summary>
public sealed record DropRow(OrganizerFolder Folder, OrganizerTable? Table);

/// <summary>The item that the user drags.</summary>
public abstract record DragSource
{
    private DragSource() { }

    public sealed record FolderDrag(OrganizerFolder Folder) : DragSource;

    /// <summary>One or more organizer tables, each with its current folder.</summary>
    public sealed record TablesDrag(IReadOnlyList<TableInFolder> Tables) : DragSource;

    /// <summary>A table (or one of its columns) from the Servers view.</summary>
    public sealed record ServersDrag(DroppedTable Dropped) : DragSource;
}

/// <summary>The result of a drop.</summary>
public abstract record DropAction
{
    private DropAction() { }

    /// <param name="Index">The position among the new siblings, as shown before the move. -1 = last.</param>
    /// <param name="Ask">A move into a different folder asks first.</param>
    public sealed record MoveFolder(OrganizerFolder Folder, OrganizerFolder? Parent, int Index, bool Ask) : DropAction;

    public sealed record MoveTables(IReadOnlyList<TableInFolder> Tables, OrganizerFolder To, int Index) : DropAction;

    public sealed record AddTable(DroppedTable Dropped, OrganizerFolder To) : DropAction;
}

/// <summary>The action of a drop (null: nothing occurs) and the row that shows it, with the line or highlight to draw.</summary>
public sealed record DropPlan(DropAction? Action, DropRow? Row, DropZone Zone)
{
    public static readonly DropPlan Nothing = new(null, null, DropZone.None);
}

/// <summary>
/// The drag-and-drop rules of the Table Organizer. They are separate from the view, so that you can test each rule.
/// Folders go into folders, or above or below other folders (never into themselves). Tables go into a folder, or
/// above or below other tables (folders are always before tables in the list). Tables from the Servers view go into a folder.
/// </summary>
public static class OrganizerDrop
{
    /// <param name="over">The row below the mouse, or null over empty space.</param>
    public static DropPlan Plan(OrganizerStore store, DragSource drag, DropRow? over, DropZone zone) => drag switch
    {
        DragSource.FolderDrag f => PlanFolder(store, f.Folder, over, zone),
        DragSource.TablesDrag t => PlanTables(t.Tables, over, zone),
        DragSource.ServersDrag s when over != null =>
            new DropPlan(new DropAction.AddTable(s.Dropped, over.Folder), new DropRow(over.Folder, null), DropZone.Into),
        _ => DropPlan.Nothing
    };

    private static DropPlan PlanFolder(OrganizerStore store, OrganizerFolder folder, DropRow? over, DropZone zone)
    {
        var parent = store.ParentOf(folder);
        if (over == null) // empty space: back to the top level
            return parent == null ? DropPlan.Nothing : new DropPlan(new DropAction.MoveFolder(folder, null, -1, Ask: false), null, DropZone.None);

        if (over.Table != null) zone = DropZone.Into; // over a table: into the folder of that table
        var target = over.Folder;
        if (ReferenceEquals(target, folder)) return DropPlan.Nothing;
        var row = new DropRow(target, null);

        if (zone == DropZone.Into)
            return OrganizerRules.IsInside(target, folder) || ReferenceEquals(target, parent)
                ? DropPlan.Nothing
                : new DropPlan(new DropAction.MoveFolder(folder, target, -1, Ask: true), row, zone);

        // Above or below a folder: among the siblings of that folder.
        var newParent = store.ParentOf(target);
        if (newParent != null && OrganizerRules.IsInside(newParent, folder)) return DropPlan.Nothing;
        var siblings = newParent?.Folders ?? store.Folders;
        var index = siblings.ToList().IndexOf(target) + (zone == DropZone.After ? 1 : 0);
        var ask = newParent != null && !ReferenceEquals(newParent, parent);
        return new DropPlan(new DropAction.MoveFolder(folder, newParent, index, ask), row, zone);
    }

    private static DropPlan PlanTables(IReadOnlyList<TableInFolder> tables, DropRow? over, DropZone zone)
    {
        if (over == null) return DropPlan.Nothing;

        if (over.Table == null) // all parts of the row of a folder: into the folder
            return tables.All(t => ReferenceEquals(t.Folder, over.Folder))
                ? DropPlan.Nothing
                : new DropPlan(new DropAction.MoveTables(tables, over.Folder, -1), over, DropZone.Into);

        if (tables.Any(t => ReferenceEquals(t.Table, over.Table))) return DropPlan.Nothing;
        var after = zone != DropZone.Before;
        var index = over.Folder.Tables.IndexOf(over.Table) + (after ? 1 : 0);
        return new DropPlan(new DropAction.MoveTables(tables, over.Folder, index), over, after ? DropZone.After : DropZone.Before);
    }
}
