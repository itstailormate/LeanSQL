using LeanSQL.Builder;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>
/// Columns with the schema of their table: dbo.Orders.Id. The builder gives each source an alias, and then SQL Server does not find
/// a name with a schema. Two tables with the same name in different schemas must not become one.
/// </summary>
public class SchemaNameImportTests
{
    private static BuilderColumn Col(string name, string type) => new() { Name = name, Type = type };

    private static readonly BuilderColumn[] Orders = { Col("Id", "int"), Col("Total", "decimal(18,2)") };

    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = Orders, ["old.Orders"] = Orders, ["dbo.Lines"] = new[] { Col("OrderId", "int"), Col("Amount", "int") }
    });

    /// <summary>In one FROM clause, SQL Server refuses the two names (error 1013). As written, the user sees that error.</summary>
    [Theory]
    [InlineData("SELECT dbo.Orders.Id AS A, old.Orders.Id AS B FROM dbo.Orders CROSS JOIN old.Orders")]
    [InlineData("SELECT old.Orders.* FROM dbo.Orders INNER JOIN old.Orders ON old.Orders.Id = dbo.Orders.Id")]
    [InlineData("SELECT Total FROM dbo.Orders WHERE EXISTS (SELECT 1 AS x FROM old.Orders WHERE old.Orders.Id = dbo.Orders.Id)")]
    public async Task Two_tables_with_the_same_name_stay_as_written(string sql)
    {
        var (result, generated) = await Check.Import(sql);
        Assert.Equal(sql + ";", ImportCheck.Flat(generated));
        Assert.Equal("two of its tables have the same name and no alias", result.Query.Parts[0].RawReason);
    }

    [Fact]
    public async Task The_same_name_in_two_SELECTs_opens_on_the_canvas()
    {
        var (result, generated) = await Check.Import("SELECT dbo.Orders.Id FROM dbo.Orders UNION ALL SELECT old.Orders.Id FROM old.Orders");
        Assert.All(result.Query.Parts, p => Assert.False(p.IsRaw));
        Assert.Equal("SELECT Orders.Id FROM dbo.Orders AS Orders UNION ALL SELECT Orders.Id FROM old.Orders AS Orders;", ImportCheck.Flat(generated));
    }

    [Fact]
    public async Task Two_tables_with_the_same_name_open_if_no_column_needs_the_schema()
    {
        var (result, _) = await Check.Import("SELECT Total FROM dbo.Orders WHERE Id IN (SELECT Id FROM old.Orders)");
        Assert.False(result.Query.Parts[0].IsRaw);
    }

    [Theory]
    [InlineData("SELECT dbo.Orders.Total * 2 AS x FROM dbo.Orders", "SELECT Orders.Total * 2 AS x FROM dbo.Orders AS Orders;")]
    [InlineData("SELECT Shop.dbo.Orders.Total * [dbo] . [Orders].Id AS x FROM Shop.dbo.Orders", "SELECT Orders.Total * [Orders].Id AS x FROM dbo.Orders AS Orders;")]
    [InlineData("SELECT Id FROM dbo.Orders WHERE dbo.Orders.Total * 2 > 5 ORDER BY dbo.Orders.Total * 3",
        "SELECT Orders.Id FROM dbo.Orders AS Orders WHERE Orders.Total * 2 > 5 ORDER BY Orders.Total * 3;")]
    public async Task An_expression_loses_the_schema(string sql, string expected)
    {
        var (_, generated) = await Check.Import(sql);
        Assert.Equal(expected, ImportCheck.Flat(generated));
    }

    [Fact]
    public async Task A_text_with_its_own_FROM_keeps_the_schema()
    {
        var (_, generated) = await Check.Import("SELECT Id FROM dbo.Orders WHERE dbo.Orders.Id + 1 > (SELECT MAX(dbo.Orders.Id) FROM dbo.Orders)");
        Assert.Contains("Orders.Id + 1 > (SELECT MAX(dbo.Orders.Id) FROM dbo.Orders)", generated);
        Assert.DoesNotContain("dbo.Orders.Id + 1", generated);
    }

    [Fact]
    public async Task A_kept_subselect_loses_the_schema_of_the_outer_table()
    {
        var (_, generated) = await Check.Import(
            "SELECT Id FROM dbo.Orders WHERE EXISTS (SELECT OrderId FROM dbo.Lines WHERE OrderId = dbo.Orders.Id UNION SELECT 1)");
        Assert.DoesNotContain("dbo.Orders.Id", generated);
        Assert.Contains("OrderId = Orders.Id", generated);
    }
}
