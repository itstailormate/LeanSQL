using LeanSQL.Services.Organizer;
using Xunit;
using static LeanSQL.Services.Organizer.DropAction;

namespace LeanSQL.Tests;

/// <summary>The target of a drag over the Table Organizer, and its result: the rules for the drop guides.</summary>
public class OrganizerDropTests
{
    private int _saves;
    private OrganizerStore NewStore() => new(new CountedOrganizerFile(new OrganizerFile(), () => _saves++));

    private static OrganizerTable T(string table) => new() { Server = "sqlserver01", Database = "SalesDb", Schema = "dbo", Table = table };

    private static OrganizerTable Add(OrganizerStore store, OrganizerFolder folder, OrganizerTable table, string? column = null) =>
        store.AddTables(folder, new[] { new DroppedTable(table, column) })[0];

    // Shop › Billing › Deep;  Other;  Shop contains T1, T2;  Other contains U
    private (OrganizerStore Store, OrganizerFolder Shop, OrganizerFolder Billing, OrganizerFolder Deep, OrganizerFolder Other,
        OrganizerTable T1, OrganizerTable T2, OrganizerTable U) Tree()
    {
        var store = NewStore();
        var shop = store.AddFolder(null, "Shop");
        var billing = store.AddFolder(shop, "Billing");
        var deep = store.AddFolder(billing, "Deep");
        var other = store.AddFolder(null, "Other");
        var t1 = Add(store, shop, T("T1"));
        var t2 = Add(store, shop, T("T2"));
        var u = Add(store, other, T("U"));
        return (store, shop, billing, deep, other, t1, t2, u);
    }

    [Theory]
    [InlineData(true, 2, DropZone.Before)]
    [InlineData(true, 12, DropZone.Into)]
    [InlineData(true, 22, DropZone.After)]
    [InlineData(false, 8, DropZone.Before)]
    [InlineData(false, 16, DropZone.After)]
    public void DropZones_TopAndBottomEdges_PlaceAboveOrBelow(bool folder, double y, DropZone expected) =>
        Assert.Equal(expected, DropZones.For(folder, y, 24));

    [Fact]
    public void Folder_IntoAnotherFolder_Asks()
    {
        var x = Tree();
        var plan = OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Other), new DropRow(x.Billing, null), DropZone.Into);
        Assert.Equal(new MoveFolder(x.Other, x.Billing, -1, Ask: true), plan.Action);
        Assert.Equal(new DropRow(x.Billing, null), plan.Row);
        Assert.Equal(DropZone.Into, plan.Zone);
    }

    [Fact]
    public void Folder_IntoItselfOrItsOwnSubfolder_OrWhereItAlreadyIs_DoesNothing()
    {
        var x = Tree();
        Assert.Null(OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Shop), new DropRow(x.Shop, null), DropZone.Into).Action);
        Assert.Null(OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Shop), new DropRow(x.Deep, null), DropZone.Into).Action);
        Assert.Null(OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Shop), new DropRow(x.Deep, null), DropZone.Before).Action);
        Assert.Null(OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Billing), new DropRow(x.Shop, null), DropZone.Into).Action);
    }

    [Fact]
    public void Folder_AboveOrBelowASibling_Reorders_WithoutAsking()
    {
        var x = Tree();
        Assert.Equal(new MoveFolder(x.Other, null, 0, Ask: false),
            OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Other), new DropRow(x.Shop, null), DropZone.Before).Action);
        Assert.Equal(new MoveFolder(x.Shop, null, 2, Ask: false),
            OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Shop), new DropRow(x.Other, null), DropZone.After).Action);
    }

    [Fact]
    public void Folder_BesideAFolderWithAnotherParent_MovesThere_AndAsks()
    {
        var x = Tree();
        Assert.Equal(new MoveFolder(x.Other, x.Shop, 1, Ask: true),
            OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Other), new DropRow(x.Billing, null), DropZone.After).Action);
    }

    [Fact]
    public void Folder_OverATable_GoesIntoThatTablesFolder()
    {
        var x = Tree();
        var plan = OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Other), new DropRow(x.Shop, x.T2), DropZone.Before);
        Assert.Equal(new MoveFolder(x.Other, x.Shop, -1, Ask: true), plan.Action);
        Assert.Equal(new DropRow(x.Shop, null), plan.Row);
        Assert.Equal(DropZone.Into, plan.Zone);
    }

    [Fact]
    public void Folder_OnEmptySpace_GoesToTheTopLevel_OnlyWhenNested()
    {
        var x = Tree();
        Assert.Equal(new MoveFolder(x.Billing, null, -1, Ask: false),
            OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Billing), null, DropZone.None).Action);
        Assert.Null(OrganizerDrop.Plan(x.Store, new DragSource.FolderDrag(x.Shop), null, DropZone.None).Action);
    }

    [Fact]
    public void Tables_OnAFolder_GoInto_NotWhenAlreadyThere()
    {
        var x = Tree();
        var drag = new DragSource.TablesDrag(new[] { new TableInFolder(x.T1, x.Shop) });
        var plan = OrganizerDrop.Plan(x.Store, drag, new DropRow(x.Other, null), DropZone.Before);
        Assert.Equal(DropZone.Into, plan.Zone);
        var move = Assert.IsType<MoveTables>(plan.Action);
        Assert.Same(x.Other, move.To);
        Assert.Equal(-1, move.Index);
        Assert.Null(OrganizerDrop.Plan(x.Store, drag, new DropRow(x.Shop, null), DropZone.Into).Action);
    }

    [Fact]
    public void Tables_AboveOrBelowATable_PlaceThere()
    {
        var x = Tree();
        var drag = new DragSource.TablesDrag(new[] { new TableInFolder(x.U, x.Other) });
        var below = Assert.IsType<MoveTables>(OrganizerDrop.Plan(x.Store, drag, new DropRow(x.Shop, x.T1), DropZone.After).Action);
        Assert.Same(x.Shop, below.To);
        Assert.Equal(1, below.Index);
        var above = Assert.IsType<MoveTables>(OrganizerDrop.Plan(x.Store, drag, new DropRow(x.Shop, x.T1), DropZone.Before).Action);
        Assert.Equal(0, above.Index);
    }

    [Fact]
    public void Tables_OntoOneOfThemselves_OrEmptySpace_DoNothing()
    {
        var x = Tree();
        var drag = new DragSource.TablesDrag(new[] { new TableInFolder(x.T1, x.Shop), new TableInFolder(x.T2, x.Shop) });
        Assert.Null(OrganizerDrop.Plan(x.Store, drag, new DropRow(x.Shop, x.T2), DropZone.After).Action);
        Assert.Null(OrganizerDrop.Plan(x.Store, drag, null, DropZone.None).Action);
    }

    [Fact]
    public void FromServers_GoesIntoTheFolderUnderTheMouse()
    {
        var x = Tree();
        var drag = new DragSource.ServersDrag(new DroppedTable(T("New"), "Col"));
        var onTable = OrganizerDrop.Plan(x.Store, drag, new DropRow(x.Other, x.U), DropZone.Before);
        Assert.Equal(new AddTable(new DroppedTable(drag.Dropped.Table, "Col"), x.Other), onTable.Action);
        Assert.Equal(new DropRow(x.Other, null), onTable.Row);
        Assert.Null(OrganizerDrop.Plan(x.Store, drag, null, DropZone.None).Action);
    }
}
