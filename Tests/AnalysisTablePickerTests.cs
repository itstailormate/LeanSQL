using LeanSQL.Views.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The tables that the centre search of the schema map shows for the typed text.</summary>
public class AnalysisTablePickerTests
{
    private static readonly TablePicker.Choice[] Tables =
    [
        new(1, "sales.WEB_ORDERLINE"),
        new(2, "sales.WEB_ORDERS"),
        new(3, "sales.ORDERS_OLD"),
        new(4, "sales.APP_ORDER_REF"),
        new(5, "app.Orders"),
    ];

    private static string[] Names(string text, int max = 200) => TablePicker.Matches(Tables, text, max).Select(c => c.Name).ToArray();

    [Fact]
    public void Matches_ContainsAnyCase_StartOfTableNameFirst()
    {
        // "orders" is at the start of ORDERS_OLD and Orders (after the schema). It is in the middle of the WEB names.
        Assert.Equal(new[] { "app.Orders", "sales.ORDERS_OLD", "sales.WEB_ORDERS" }, Names("orders"));
    }

    [Fact]
    public void Matches_SchemaPartCounts()
    {
        Assert.Equal(new[] { "app.Orders" }, Names("app."));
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
