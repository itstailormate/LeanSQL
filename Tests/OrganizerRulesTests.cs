using LeanSQL.Services;
using LeanSQL.Services.Organizer;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Table Organizer rules: the merge of dropped tables and columns, colours, item states.</summary>
public class OrganizerRulesTests
{
    private static OrganizerTable T(string server, string db, string schema, string table, params string[] columns) =>
        new() { Server = server, Database = db, Schema = schema, Table = table, Columns = columns.ToList() };

    [Fact]
    public void AddOrMerge_NewTable_AddsWithColumn()
    {
        var folder = new OrganizerFolder { Name = "Shop orders" };
        OrganizerRules.AddOrMerge(folder, T("sqlserver01", "SalesDb", "dbo", "Result"), "Value");
        Assert.Single(folder.Tables);
        Assert.Equal(new[] { "Value" }, folder.Tables[0].Columns);
    }

    [Fact]
    public void AddOrMerge_SameTableDifferentCase_Merges()
    {
        var folder = new OrganizerFolder { Tables = { T("SQLSERVER01", "SalesDb", "dbo", "Result", "ResultId") } };
        var item = OrganizerRules.AddOrMerge(folder, T("sqlserver01", "salesdb", "DBO", "result"), "Value");
        Assert.Single(folder.Tables);
        Assert.Same(folder.Tables[0], item);
        Assert.Equal(new[] { "ResultId", "Value" }, item.Columns);
    }

    [Fact]
    public void AddOrMerge_WholeTableOnColumnItem_ClearsColumns()
    {
        var folder = new OrganizerFolder { Tables = { T("s", "d", "dbo", "Result", "A") } };
        OrganizerRules.AddOrMerge(folder, T("s", "d", "dbo", "Result"), null);
        Assert.Empty(folder.Tables[0].Columns);
    }

    [Fact]
    public void AddOrMerge_ColumnAlreadyThere_NotDuplicated()
    {
        var folder = new OrganizerFolder { Tables = { T("s", "d", "dbo", "Result", "A") } };
        OrganizerRules.AddOrMerge(folder, T("s", "d", "dbo", "Result"), "a");
        Assert.Equal(new[] { "A" }, folder.Tables[0].Columns);
    }

    [Fact]
    public void AddOrMerge_DoesNotKeepTheDroppedInstance()
    {
        // The dragged item can still be in a different folder (a move). The folder gets its own copy.
        var folder = new OrganizerFolder();
        var dropped = T("s", "d", "dbo", "Result", "A");
        var item = OrganizerRules.AddOrMerge(folder, dropped, null);
        Assert.NotSame(dropped, item);
        Assert.Equal(new[] { "A" }, item.Columns);
    }

    [Theory]
    [InlineData("#1d9e75", true, "#1D9E75")]
    [InlineData("1D9E75", true, "#1D9E75")]
    [InlineData(" #378ADD ", true, "#378ADD")]
    [InlineData("#abc", false, "")]
    [InlineData("#12345G", false, "")]
    [InlineData("", false, "")]
    [InlineData("#1234567", false, "")]
    public void TryParseHex(string input, bool ok, string normalized)
    {
        Assert.Equal(ok, OrganizerColors.TryParseHex(input, out var result));
        if (ok) Assert.Equal(normalized, result);
    }

    [Fact]
    public void IsInside_SelfAndDescendant_True_Sibling_False()
    {
        var billing = new OrganizerFolder { Name = "Billing" };
        var shop = new OrganizerFolder { Name = "Shop", Folders = { billing } };
        var other = new OrganizerFolder { Name = "Other" };
        Assert.True(OrganizerRules.IsInside(shop, shop));
        Assert.True(OrganizerRules.IsInside(billing, shop));
        Assert.False(OrganizerRules.IsInside(other, shop));
        Assert.False(OrganizerRules.IsInside(shop, billing));
    }

    [Fact]
    public void StateOf_AllCases()
    {
        var known = new List<Metadata.ObjectInfo> { new("dbo", "Result") };
        Assert.Equal(ItemState.NotConnected, OrganizerRules.StateOf(false, known, "dbo", "Result"));
        Assert.Equal(ItemState.Unknown, OrganizerRules.StateOf(true, null, "dbo", "Result"));
        Assert.Equal(ItemState.Ok, OrganizerRules.StateOf(true, known, "DBO", "result"));
        Assert.Equal(ItemState.NotFound, OrganizerRules.StateOf(true, known, "dbo", "OldOrders"));
    }

    [Fact]
    public void SameServer_UsesTheAppsServerRules()
    {
        Assert.True(OrganizerRules.SameServer("SQLSERVER01", "sqlserver01"));
        Assert.True(OrganizerRules.SameServer("tcp:sqlserver01,1433", "sqlserver01"));
        Assert.False(OrganizerRules.SameServer("sqlserver01", "sqlserver02"));
    }

    [Fact]
    public void ForTheme()
    {
        Assert.Equal(10, OrganizerColors.Presets.Count);
        Assert.Equal("#2A6FB8", OrganizerColors.ForTheme("#378ADD", ThemeKind.Light));
        Assert.Equal("#2A6FB8", OrganizerColors.ForTheme("#378add", ThemeKind.Light));
        Assert.Equal("#378ADD", OrganizerColors.ForTheme("#378ADD", ThemeKind.Dark));
        Assert.Equal("#112233", OrganizerColors.ForTheme("#112233", ThemeKind.Light));
    }

    [Fact]
    public void AddOrMerge_ColumnOnWholeTableItem_StaysWholeTable()
    {
        // "All columns" already includes the dropped column. The app must not make the selection smaller without a
        // message, because the user selected all columns.
        var folder = new OrganizerFolder { Tables = { T("s", "d", "dbo", "Result") } };
        OrganizerRules.AddOrMerge(folder, T("s", "d", "dbo", "Result"), "Value");
        OrganizerRules.AddOrMerge(folder, T("s", "d", "dbo", "Result", "A", "B"), null);
        Assert.Empty(folder.Tables.Single().Columns);
    }

    [Fact]
    public void FolderPaths_ListsEveryFolderWithItsPath()
    {
        var billing = new OrganizerFolder { Name = "Billing" };
        var shop = new OrganizerFolder { Name = "Shop orders", Folders = { billing } };
        var other = new OrganizerFolder { Name = "Other" };
        var paths = OrganizerRules.FolderPaths(new[] { shop, other });
        Assert.Equal(new[] { "Shop orders", "Shop orders › Billing", "Other" }, paths.Select(p => p.Path));
        Assert.Same(billing, paths[1].Folder);
    }

    [Fact]
    public void SplitByServer_GroupsConnected_LeavesOutTheRest()
    {
        var tables = new[]
        {
            T("SQLSERVER01", "SalesDb", "dbo", "Result"), T("sqlserver01", "Billing", "sales", "Invoice"),
            T("reports01", "Reports", "report", "Fact"), T("offline01", "X", "dbo", "Y")
        };
        var connected = new[] { "sqlserver01", "REPORTS01" };
        var (open, leftOut) = OrganizerRules.SplitByServer(tables, server => connected.FirstOrDefault(c => OrganizerRules.SameServer(c, server)));
        Assert.Equal(2, open.Count);
        Assert.Equal(new[] { "sqlserver01", "REPORTS01" }, open.Select(g => g.Session));
        Assert.Equal(new[] { "Result", "Invoice" }, open[0].Tables.Select(t => t.Table)); // two databases, one server: one Visual Query
        Assert.Equal("Fact", open[1].Tables.Single().Table);
        Assert.Equal("Y", leftOut.Single().Table);
    }
}
