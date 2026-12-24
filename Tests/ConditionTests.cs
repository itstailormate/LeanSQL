using System.Text.RegularExpressions;
using System.Windows;
using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Views.Builder;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The three types of conditions (column, subquery, SQL), and the filter row that changes one type into another.</summary>
public class ConditionTests
{
    private static readonly Dictionary<string, IReadOnlyList<BuilderColumn>> Catalog = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = new BuilderColumn[] { new() { Name = "Id", Type = "int" }, new() { Name = "CustomerId", Type = "int" } },
        ["dbo.Customers"] = new BuilderColumn[] { new() { Name = "Id", Type = "int" }, new() { Name = "Name", Type = "nvarchar(50)" } }
    };

    private static async Task<Query> Import(string sql) => (await SqlImport.ImportAsync(sql, "Shop", (_, schema, table) =>
        Task.FromResult(Catalog.TryGetValue($"{schema}.{table}", out var columns) ? columns : null))).Query;

    private static string Flat(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    // ───────────────────────────── model ─────────────────────────────

    [Fact]
    public async Task Removing_the_first_source_keeps_the_filters_that_do_not_use_it()
    {
        var q = await Import("""
            SELECT c.Name FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.CustomerId
            WHERE EXISTS (SELECT x.Id FROM dbo.Orders x WHERE x.CustomerId = 3) AND (c.Id = 1 OR c.Name = 'A')
            """);
        var block = q.Parts[0];
        block.RemoveTable(block.Tables[0]);
        var sql = Flat(SqlGenerator.Generate(q));
        Assert.Contains("WHERE EXISTS ( SELECT x.Id FROM dbo.Orders AS x WHERE x.CustomerId = 3 )", sql);
        Assert.Contains("AND (c.Id = 1 OR c.Name = 'A')", sql);
    }

    [Fact]
    public async Task Removing_a_source_removes_the_filters_on_its_columns()
    {
        var q = await Import("""
            SELECT c.Name FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.CustomerId
            WHERE o.Id > 5 AND o.Id IN (SELECT x.Id FROM dbo.Orders x) AND c.Id = 1
            """);
        var block = q.Parts[0];
        block.RemoveTable(block.Tables[0]);
        Assert.Equal("Id", Assert.IsType<ColumnCondition>(Assert.Single(block.Filters)).Left.Column);
    }

    [Theory]
    [InlineData("EXISTS (SELECT o.Id FROM dbo.Orders AS o)", "EXISTS ( SELECT o.Id FROM dbo.Orders AS o )")]
    [InlineData("1 = 1", "1 = 1")]
    public async Task A_condition_without_a_column_opens_when_the_source_has_no_known_columns(string condition, string expected)
    {
        var q = await Import($"SELECT COUNT(*) AS N FROM #work AS w WHERE {condition}");
        Assert.False(q.Parts[0].IsRaw);
        Assert.Contains($"WHERE {expected};", Flat(SqlGenerator.Generate(q)));
    }

    // ───────────────────────────── filter row ─────────────────────────────

    private static (QueryBlock Block, FilterRow Row) RowFor(Query q)
    {
        var block = q.Parts[0];
        return (block, new FilterRow(block.Filters[0], block.Filters, block.Tables, () => { }, () => q.NewSubquery(block)));
    }

    [Fact]
    public async Task A_subselect_operator_replaces_the_filter_in_the_block()
    {
        var (block, row) = RowFor(await Import("SELECT o.Id FROM dbo.Orders o WHERE o.CustomerId = 3"));
        row.Op = CompareOp.NotInSubquery;
        var filter = Assert.IsType<SubqueryCondition>(Assert.Single(block.Filters));
        Assert.Same(filter, row.Model);
        Assert.Equal("CustomerId", filter.Column?.Column);
        Assert.Equal(CompareOp.NotInSubquery, row.Op);
        Assert.Equal((Visibility.Visible, Visibility.Collapsed), (row.SubqueryVisibility, row.ValueVisibility));
    }

    [Fact]
    public async Task Going_through_the_subselect_operators_keeps_the_column_and_the_value()
    {
        var (block, row) = RowFor(await Import("SELECT o.Id FROM dbo.Orders o WHERE o.CustomerId = 3"));
        row.Op = CompareOp.InSubquery;
        var subquery = Assert.IsType<SubqueryCondition>(block.Filters[0]).Subquery;
        row.Op = CompareOp.Exists;
        var exists = Assert.IsType<SubqueryCondition>(block.Filters[0]);
        Assert.Null(exists.Column);
        Assert.Same(subquery, exists.Subquery);
        row.Op = CompareOp.Less;
        var comparison = Assert.IsType<ColumnCondition>(Assert.Single(block.Filters));
        Assert.Equal(("CustomerId", "3", CompareOp.Less), (comparison.Left.Column, comparison.Value, comparison.Op));
    }

    [Fact]
    public async Task The_column_picker_also_changes_the_column_of_an_in_subselect()
    {
        var (block, row) = RowFor(await Import("SELECT o.Id FROM dbo.Orders o WHERE o.CustomerId IN (SELECT c.Id FROM dbo.Customers c)"));
        row.Column = "Id";
        Assert.Equal("Id", Assert.IsType<SubqueryCondition>(block.Filters[0]).Column?.Column);
    }

    [Fact]
    public async Task An_exists_filter_without_known_columns_stays_an_exists_filter()
    {
        var (block, row) = RowFor(await Import("SELECT COUNT(*) AS N FROM #work AS w WHERE EXISTS (SELECT o.Id FROM dbo.Orders AS o)"));
        row.Op = CompareOp.Equal;
        Assert.Equal(CompareOp.Exists, row.Op);
        row.Op = CompareOp.NotExists;
        Assert.Contains("WHERE NOT EXISTS (", Flat(SqlGenerator.WhereText(new Query(), block)));
    }

    // ───────────────────────────── brackets around OR ─────────────────────────────

    private static async Task<QueryBlock> Orders(string end = "") => (await Import("SELECT o.Id FROM dbo.Orders o " + end)).Parts[0];

    private static string Where(QueryBlock block) => Flat(SqlGenerator.WhereText(new Query(), block));

    [Theory]
    [InlineData("o.Id = 1 OR o.Id = 2", "( o.Id = 1 OR o.Id = 2 )")]
    [InlineData("o.Id = 1 or o.Id = 2 AND 1 = 1", "( o.Id = 1 or o.Id = 2 AND 1 = 1 )")]
    [InlineData("(o.Id = 1 OR o.Id = 2)", "(o.Id = 1 OR o.Id = 2)")]
    [InlineData("(o.Id = 1 OR o.Id = 2) AND 1 = 1", "(o.Id = 1 OR o.Id = 2) AND 1 = 1")]
    [InlineData("o.Id = 1 AND 'a OR b' = 'x'", "o.Id = 1 AND 'a OR b' = 'x'")]
    [InlineData("o.Id = 1 OR", "o.Id = 1 OR")] // the user still types
    public async Task A_typed_or_beside_a_different_condition_gets_brackets(string typed, string expected)
    {
        var block = await Orders("WHERE o.Id > 0");
        block.Filters.Add(new SqlCondition { Sql = typed });
        Assert.Equal($"WHERE o.Id > 0 AND {expected}", Where(block));
        block.Filters.Reverse();
        Assert.Equal($"WHERE {expected} AND o.Id > 0", Where(block));
    }

    [Fact]
    public async Task A_typed_or_alone_gets_no_brackets()
    {
        var block = await Orders();
        block.Filters.Add(new SqlCondition { Sql = "o.Id = 1 OR o.Id = 2" });
        Assert.Equal("WHERE o.Id = 1 OR o.Id = 2", Where(block));
    }

    [Fact]
    public async Task A_comment_after_a_typed_or_does_not_hide_the_bracket()
    {
        var block = await Orders("WHERE o.Id > 0");
        block.Filters.Add(new SqlCondition { Sql = "o.Id = 1 OR o.Id = 2 -- two orders" });
        Assert.Contains("-- two orders\n)", SqlGenerator.WhereText(new Query(), block));
    }

    [Fact]
    public async Task A_typed_or_gets_brackets_in_having_and_in_on()
    {
        var q = await Import("SELECT o.CustomerId, COUNT(*) AS N FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.CustomerId " +
                             "GROUP BY o.CustomerId HAVING COUNT(o.Id) > 1");
        var or = new SqlCondition { Sql = "1 = 2 OR 1 = 3" };
        q.Parts[0].GroupFilters.Add(or);
        q.Parts[0].Joins[0].Conditions.Add(or.Clone());
        var sql = Flat(SqlGenerator.Generate(q));
        Assert.Contains("ON c.Id = o.CustomerId AND ( 1 = 2 OR 1 = 3 )", sql);
        Assert.Contains("HAVING COUNT(o.Id) > 1 AND ( 1 = 2 OR 1 = 3 )", sql);
    }
}
