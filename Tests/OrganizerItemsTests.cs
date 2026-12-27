using LeanSQL.Explorer;
using LeanSQL.Models;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;
using LeanSQL.Views.Organizer;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The folders and tables that the Table Organizer tree shows, and how the filter keeps the path to a match.</summary>
public class OrganizerItemsTests
{
    private static OrganizerTable T(string schema, string table, string db = "SalesDb", params string[] columns) =>
        new() { Server = "sqlserver01", Database = db, Schema = schema, Table = table, Columns = columns.ToList() };

    private static List<FolderItem> Build(params OrganizerFolder[] folders) =>
        OrganizerItems.Build(folders, ThemeKind.Dark, new HashSet<Guid>());

    [Fact]
    public void TableItem_Display_And_Columns()
    {
        var folder = new OrganizerFolder { Name = "Shop", Tables = { T("dbo", "Result", "SalesDb", "ResultId", "Value"), T("dbo", "Parcel") } };
        var items = Build(folder)[0].Children.OfType<TableItem>().ToList();
        Assert.Equal("dbo.Result", items[0].Display);
        Assert.Equal("· ResultId, Value", items[0].Columns);
        Assert.Equal("", items[1].Columns);
    }

    [Fact]
    public void TableItem_Location_OnEveryTable()
    {
        var folder = new OrganizerFolder { Tables = { T("sales", "Invoice"), T("sales", "InvoiceLine"), T("report", "FactOrder", "Reports") } };
        var items = Build(folder)[0].Children.OfType<TableItem>().ToList();
        Assert.Equal(new[] { "sqlserver01 · SalesDb", "sqlserver01 · SalesDb", "sqlserver01 · Reports" }, items.Select(i => i.Location));
    }

    [Fact]
    public void FolderItem_Children_FoldersBeforeTables()
    {
        var folder = new OrganizerFolder { Tables = { T("dbo", "Result") }, Folders = { new OrganizerFolder { Name = "Billing" } } };
        var children = Build(folder)[0].Children;
        Assert.IsType<FolderItem>(children[0]);
        Assert.IsType<TableItem>(children[1]);
    }

    [Fact]
    public void FolderItem_IconColor_FollowsTheme()
    {
        var folder = new OrganizerFolder { Color = "#378ADD" };
        var item = Build(folder)[0];
        Assert.Equal("#378ADD", item.IconColor);
        item.RefreshColor(ThemeKind.Light);
        Assert.Equal("#2A6FB8", item.IconColor);
        Assert.Null(Build(new OrganizerFolder())[0].IconColor);
    }

    [Fact]
    public void Filter_KeepsAncestorsOfMatch()
    {
        var billing = new OrganizerFolder { Name = "Billing", Tables = { T("sales", "Invoice") } };
        var shop = new OrganizerFolder { Name = "Shop orders", Folders = { billing }, Tables = { T("dbo", "Result") } };
        var root = Build(shop)[0];
        OrganizerItems.ApplyFilter(new[] { root }, "invoice");
        var billingItem = (FolderItem)root.Children[0];
        Assert.True(root.IsVisible);
        Assert.True(billingItem.IsVisible);
        Assert.True(billingItem.Children[0].IsVisible);
        Assert.False(root.Children[1].IsVisible); // dbo.Result
    }

    [Fact]
    public void Filter_FolderNameMatch_ShowsItsContents_EmptyShowsAll()
    {
        var shop = new OrganizerFolder { Name = "Shop orders", Tables = { T("dbo", "Result") } };
        var other = new OrganizerFolder { Name = "Other" };
        var items = Build(shop, other);
        OrganizerItems.ApplyFilter(items, "shop");
        Assert.True(items[0].Children[0].IsVisible);
        Assert.False(items[1].IsVisible);
        OrganizerItems.ApplyFilter(items, "");
        Assert.True(items[1].IsVisible);
    }

    private static readonly ServerSession Session = new(new ConnectionProfile { Server = "sqlserver01" }, null);

    [Fact]
    public void FromExplorer_Table_Column_And_View()
    {
        var table = OrganizerRules.FromExplorer(ExplorerBuilder.TableNode(Session, "SalesDb", "dbo", "Result"));
        Assert.NotNull(table);
        Assert.Equal(("sqlserver01", "SalesDb", "dbo", "Result"), (table!.Table.Server, table.Table.Database, table.Table.Schema, table.Table.Table));
        Assert.Null(table.Column);

        var column = OrganizerRules.FromExplorer(new ExplorerNode(NodeKind.Column, "Value", Session)
            { Database = "SalesDb", TableSchema = "dbo", TableName = "Result" });
        Assert.Equal("Result", column!.Table.Table);
        Assert.Equal("Value", column.Column);

        Assert.Null(OrganizerRules.FromExplorer(new ExplorerNode(NodeKind.View, "dbo.V", Session) { Database = "SalesDb", Schema = "dbo", ObjectName = "V" }));
        Assert.Null(OrganizerRules.FromExplorer(new ExplorerNode(NodeKind.Column, "X", Session) { Database = "SalesDb" })); // a column of a view
    }

    [Fact]
    public void SetExpanded_FolderAndEveryFolderInside()
    {
        var deep = new OrganizerFolder { Name = "Deep" };
        var billing = new OrganizerFolder { Name = "Billing", Folders = { deep } };
        var shop = new OrganizerFolder { Name = "Shop", Folders = { billing } };
        var other = new OrganizerFolder { Name = "Other" };
        var items = Build(shop, other);
        var shopItem = items[0];
        var billingItem = (FolderItem)shopItem.Children[0];
        var deepItem = (FolderItem)billingItem.Children[0];

        OrganizerItems.SetExpanded(new[] { shopItem }, true);
        Assert.True(shopItem.IsExpanded && billingItem.IsExpanded && deepItem.IsExpanded);
        Assert.False(items[1].IsExpanded);

        OrganizerItems.SetExpanded(items, false);
        Assert.False(shopItem.IsExpanded || billingItem.IsExpanded || deepItem.IsExpanded);
    }

    [Fact]
    public void Filter_OpensTheWayToAMatch_OnlyWhileFiltering()
    {
        var billing = new OrganizerFolder { Name = "Billing", Tables = { T("sales", "Invoice") } };
        var shop = new OrganizerFolder { Name = "Shop orders", Folders = { billing } };
        var expanded = new HashSet<Guid>();
        var root = OrganizerItems.Build(new[] { shop }, ThemeKind.Dark, expanded)[0];
        var billingItem = (FolderItem)root.Children[0];

        OrganizerItems.ApplyFilter(new[] { root }, "invoice");
        Assert.True(root.IsExpanded && billingItem.IsExpanded);
        Assert.Empty(expanded); // not saved as a selection of the user

        OrganizerItems.ApplyFilter(new[] { root }, "");
        Assert.False(root.IsExpanded || billingItem.IsExpanded);
    }

    [Fact]
    public void Filter_KeepsFoldersTheUserOpened_AndClosingOneDuringAFilterSticks()
    {
        var billing = new OrganizerFolder { Name = "Billing", Tables = { T("sales", "Invoice") } };
        var shop = new OrganizerFolder { Name = "Shop orders", Folders = { billing } };
        var root = Build(shop)[0];
        root.IsExpanded = true;                      // the selection of the user
        var billingItem = (FolderItem)root.Children[0];

        OrganizerItems.ApplyFilter(new[] { root }, "invoice");
        billingItem.IsExpanded = false;              // the user closed it while a filter was on
        Assert.False(billingItem.IsExpanded);

        OrganizerItems.ApplyFilter(new[] { root }, "");
        Assert.True(root.IsExpanded);
        Assert.False(billingItem.IsExpanded);
    }
}
