using LeanSQL.Views.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Which tables the schema map's centre search lists for what's typed.</summary>
public class AnalysisTablePickerTests
{
    private static readonly TablePicker.Choice[] Tables =
    [
        new(1, "ods.SHOP_ORDERLINE"),
        new(2, "ods.SHOP_ORDERS"),
        new(3, "ods.ORDERS_ARCHIVE"),
        new(4, "ods.CRM_ORDER_REF"),
        new(5, "mm.Orders"),
    ];

    private static string[] Names(string text, int max = 200) => TablePicker.Matches(Tables, text, max).Select(c => c.Name).ToArray();

    [Fact]
    public void Matches_ContainsAnyCase_StartOfTableNameFirst()
    {
        // "orders" starts ORDERS_ARCHIVE and Orders (after the schema); it's inside the SHOP ones.
        Assert.Equal(new[] { "mm.Orders", "ods.ORDERS_ARCHIVE", "ods.SHOP_ORDERS" }, Names("orders"));
    }

    [Fact]
    public void Matches_SchemaPartCounts()
    {
        Assert.Equal(new[] { "mm.Orders" }, Names("mm."));
    }

    [Fact]
    public void Matches_EmptyText_ListsAll_UpToMax()
    {
        Assert.Equal(5, Names("").Length);
        Assert.Equal(2, Names("", max: 2).Length);
    }

    [Fact]
    public void Matches_NothingFound_Empty() => Assert.Empty(Names("zzz"));
}
