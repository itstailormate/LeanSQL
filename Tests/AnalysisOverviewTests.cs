using LeanSQL.Services.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The numbers of the Overview tab: tiles, breakdown, column types, findings, largest tables and the filtered list.</summary>
public class AnalysisOverviewTests
{
    private static AnalysedColumn C(int ord, string name = "c", string type = "int", short max = 4, bool key = false) =>
        new(ord, name, type, max, false, key);

    private static AnalysedTable T(int id, string name, long rows = 10, long usedKb = 8, string schema = "dbo",
        params AnalysedColumn[] cols) =>
        new(id, schema, name, OverviewStatsTestHelp.Prefix(name), rows, usedKb * 2, usedKb, cols.Length == 0 ? [C(1)] : cols);

    private static DatabasePicture P(params AnalysedTable[] tables) => new("srv", "db", tables, [], []);

    [Fact]
    public void Stats_EmptyPicture_AllZero()
    {
        var p = P();
        Assert.Equal(new Tiles(0, 0, 0, 0, 0, 0, 0, 0, 0), OverviewStats.Tiles(p));
        Assert.Empty(OverviewStats.Breakdown(p, GroupBy.Schema));
        Assert.Empty(OverviewStats.ColumnTypes(p));
        Assert.Empty(OverviewStats.Largest(p, LargestBy.Size, GroupBy.Schema));
        Assert.Empty(OverviewStats.Tables(p, GroupBy.Schema, OverviewFilter.None));
        var findings = OverviewStats.Findings(p);
        Assert.Equal(4, findings.Count);
        Assert.All(findings.Values, v => Assert.Equal(0, v));
    }

    [Fact]
    public void Tiles_CountEverything()
    {
        var p = P(T(1, "ERP_A", rows: 0, schema: "x", cols: [C(1, key: true), C(2)]), T(2, "ERP_B", rows: 5), T(3, "B", rows: 7));
        var t = OverviewStats.Tiles(p);
        Assert.Equal(new Tiles(Schemas: 2, Prefixes: 2, Tables: 3, EmptyTables: 1, Columns: 4, Rows: 12, UsedKb: 24, ReservedKb: 48,
            WithoutKey: 2), t);
    }

    [Fact]
    public void GroupOf_Prefix_TextBeforeFirstUnderscore()
    {
        Assert.Equal("ERP", OverviewStats.GroupOf(T(1, "ERP_Orders"), GroupBy.Prefix));
        Assert.Equal("Orders", OverviewStats.GroupOf(T(1, "Orders"), GroupBy.Prefix));
        Assert.Equal("", OverviewStats.GroupOf(T(1, "_x"), GroupBy.Prefix));
        Assert.Equal("dbo", OverviewStats.GroupOf(T(1, "ERP_Orders"), GroupBy.Schema));
    }

    [Fact]
    public void Findings_WideRow_Over8060Only()
    {
        var p = P(T(1, "A", cols: [C(1, type: "char", max: 8060)]), T(2, "B", cols: [C(1, type: "char", max: 8061)]));
        Assert.Equal(1, OverviewStats.Findings(p)[Finding.WideRow]);
        Assert.False(OverviewStats.Has(p.Table(1)!, Finding.WideRow));
        Assert.True(OverviewStats.Has(p.Table(2)!, Finding.WideRow));
    }

    [Fact]
    public void Findings_NoKey_Empty_HasMax()
    {
        var p = P(T(1, "A", rows: 0, cols: [C(1, key: true)]), T(2, "B", cols: [C(1, type: "nvarchar", max: -1)]));
        var f = OverviewStats.Findings(p);
        Assert.Equal(1, f[Finding.NoKey]);
        Assert.Equal(1, f[Finding.Empty]);
        Assert.Equal(1, f[Finding.HasMax]);
    }

    [Fact]
    public void Largest_Top15_BySize_TiesByName()
    {
        var tables = Enumerable.Range(1, 20).Select(i => T(i, "T" + i.ToString("00"), usedKb: i <= 2 ? 100 : i)).ToArray();
        var top = OverviewStats.Largest(P(tables), LargestBy.Size, GroupBy.Schema);
        Assert.Equal(15, top.Count);
        Assert.Equal(new[] { "T01", "T02", "T20" }, top.Take(3).Select(l => l.Table.Name));
    }

    [Fact]
    public void Largest_ByWidth_UsesDeclaredWidth()
    {
        var p = P(T(1, "Narrow", cols: [C(1)]), T(2, "Wide", cols: [C(1, type: "char", max: 500)]));
        Assert.Equal("Wide", OverviewStats.Largest(p, LargestBy.Width, GroupBy.Schema)[0].Table.Name);
    }

    [Fact]
    public void Breakdown_SharesSumToOne_OrderedBySize()
    {
        var b = OverviewStats.Breakdown(P(T(1, "A", schema: "s1", usedKb: 1), T(2, "B", schema: "s2", usedKb: 3)), GroupBy.Schema);
        Assert.Equal(new[] { "s2", "s1" }, b.Select(g => g.Group));
        Assert.Equal(1.0, b.Sum(g => g.Share), 9);
        Assert.Equal(0.75, b[0].Share, 9);
    }

    [Fact]
    public void Breakdown_ZeroTotal_SharesZero()
    {
        var b = OverviewStats.Breakdown(P(T(1, "A", usedKb: 0)), GroupBy.Schema);
        Assert.Equal(0.0, Assert.Single(b).Share);
    }

    [Fact]
    public void ColumnTypes_CountDescending_ThenName()
    {
        var p = P(T(1, "A", cols: [C(1, type: "varchar"), C(2, type: "int"), C(3, type: "int"), C(4, type: "bit")]));
        Assert.Equal(new[] { ("int", 2), ("bit", 1), ("varchar", 1) }, OverviewStats.ColumnTypes(p));
    }

    [Fact]
    public void Tables_Filter_TextMatchesTableOrColumnName_CaseInsensitive()
    {
        var p = P(T(1, "Customer"), T(2, "Parcel", cols: [C(1, name: "CustomerId")]), T(3, "Other"));
        var hits = OverviewStats.Tables(p, GroupBy.Schema, OverviewFilter.None with { Text = "customer" });
        Assert.Equal(new[] { 1, 2 }, hits.Select(l => l.Table.ObjectId));
    }

    [Fact]
    public void Tables_Filter_Combined_AllMustMatch()
    {
        var p = P(
            T(1, "A", schema: "s1", cols: [C(1, type: "xml", max: -1)]),
            T(2, "B", schema: "s1", cols: [C(1, type: "xml", max: -1, key: true)]),
            T(3, "C", schema: "s2", cols: [C(1, type: "xml", max: -1)]),
            T(4, "D", schema: "s1", cols: [C(1, type: "int")]));
        var f = new OverviewFilter("s1", "xml", Finding.NoKey, null);
        Assert.Equal(new[] { 1 }, OverviewStats.Tables(p, GroupBy.Schema, f).Select(l => l.Table.ObjectId));
    }

    [Fact]
    public void TableLine_KbPerRow_NullWhenEmpty()
    {
        var lines = OverviewStats.Tables(P(T(1, "A", rows: 0), T(2, "B", rows: 4, usedKb: 8)), GroupBy.Schema, OverviewFilter.None);
        Assert.Null(lines[0].KbPerRow);
        Assert.Equal(2.0, lines[1].KbPerRow);
    }

    [Fact]
    public void TypeText_LengthsAndMax()
    {
        Assert.Equal("varchar(50)", OverviewStats.TypeText(C(1, type: "varchar", max: 50)));
        Assert.Equal("nvarchar(50)", OverviewStats.TypeText(C(1, type: "nvarchar", max: 100)));
        Assert.Equal("nvarchar(max)", OverviewStats.TypeText(C(1, type: "nvarchar", max: -1)));
        Assert.Equal("xml", OverviewStats.TypeText(C(1, type: "xml", max: -1)));
        Assert.Equal("int", OverviewStats.TypeText(C(1)));
    }
}

internal static class OverviewStatsTestHelp
{
    public static string Prefix(string name) { var i = name.IndexOf('_'); return i < 0 ? name : name[..i]; }
}
