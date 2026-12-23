using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.Merge;
using Xunit;
using static LeanSQL.Tests.ImportCheck;
using static LeanSQL.Tests.QueryMergeTests;

namespace LeanSQL.Tests;

/// <summary>A query becomes one more part of the result of a different one.</summary>
public class QueryMergeUnionTests
{
    private const string Ids = "SELECT o.CustomerId, o.Status FROM dbo.Orders AS o";
    private const string To = "SELECT c.CustomerId, c.Status FROM dbo.Customers AS c";

    private static MergeResult Union(QueryMerge merge, SetOperator op = SetOperator.UnionAll)
    {
        Assert.Null(merge.WhyNot);
        Assert.Null(merge.WhyNoUnion(merge.Targets[^1]));
        var result = merge.ApplyUnion(new UnionChoices("Late", op));
        SqlImport.Parse(SqlGenerator.Generate(result.Query)); // throws if it is not valid
        return result;
    }

    private static string Sql(MergeResult result) => Flat(SqlGenerator.Generate(result.Query));

    private static async Task<string?> WhyNot(string from, string to, int target = 0)
    {
        var merge = await Merge(from, to);
        return merge.WhyNoUnion(merge.Targets[target]);
    }

    // ───────────────────────────── the new part ─────────────────────────────

    [Theory]
    [InlineData(SetOperator.UnionAll, "UNION ALL")]
    [InlineData(SetOperator.Union, "UNION")]
    [InlineData(SetOperator.Except, "EXCEPT")]
    [InlineData(SetOperator.Intersect, "INTERSECT")]
    public async Task A_query_becomes_the_last_part(SetOperator op, string text)
    {
        var (from, to) = (await Open(Ids), await Open(To));
        var before = (SqlGenerator.Generate(from), SqlGenerator.Generate(to));
        var result = Union(new QueryMerge(from, "Late", to, "Customers"), op);
        Assert.Equal($"{To} {text} {Ids};", Sql(result));
        Assert.Empty(result.Notes);
        Assert.Equal("as Part 2", result.Place);
        Assert.Same(result.Query.Parts[1], result.Block);
        Assert.Contains(result.Box, result.Block.Tables);
        Assert.Equal(before, (SqlGenerator.Generate(from), SqlGenerator.Generate(to)));
    }

    [Fact]
    public async Task Its_ctes_and_variables_come_along()
    {
        var merge = await Merge($"DECLARE @n int = 1; WITH src AS ({Ids}) SELECT s.CustomerId, s.Status FROM src AS s WHERE s.Status > @n",
                                $"DECLARE @n int = 2; WITH src AS ({To}) SELECT s.CustomerId, s.Status FROM src AS s WHERE s.Status > @n");
        var sql = Sql(Union(merge));
        Assert.Contains($"WITH src AS ( {To} ), src2 AS ( {Ids} ) SELECT", sql);
        Assert.EndsWith("FROM src AS s WHERE s.Status > @n UNION ALL SELECT s.CustomerId, s.Status FROM src2 AS s WHERE s.Status > @n2;", sql);
    }

    [Theory]
    [InlineData($"{Ids} UNION {To}")]
    [InlineData("SELECT TOP (5) o.CustomerId, o.Status FROM dbo.Orders AS o ORDER BY o.Id DESC")]
    public async Task Sql_text_becomes_a_cte_first(string from)
    {
        var merge = await Merge(from, To);
        Assert.True(merge.UnionNeedsCte);
        var result = Union(merge, SetOperator.Except);
        Assert.Equal($"WITH Late AS ( {from} ) {To} EXCEPT SELECT l.CustomerId, l.Status FROM Late AS l;", Sql(result));
        Assert.Contains(result.Notes, n => n.Text.Contains("CTE Late"));
    }

    [Fact]
    public async Task A_different_database_gets_its_name()
    {
        var from = await Open(Ids);
        from.MoveTo("Other");
        var result = Union(new QueryMerge(from, "Late", await Open(To), "Customers"));
        Assert.EndsWith("UNION ALL SELECT o.CustomerId, o.Status FROM Other.dbo.Orders AS o;", Sql(result));
    }

    // ───────────────────────────── the sort ─────────────────────────────

    [Fact]
    public async Task A_sort_by_a_column_of_the_result_stays()
    {
        var result = Union(await Merge(Ids, $"{To} ORDER BY c.Status DESC"));
        Assert.EndsWith("FROM dbo.Orders AS o ORDER BY Status DESC;", Sql(result));
        Assert.False(Assert.Single(result.Notes).IsWarning);
    }

    [Theory]
    [InlineData("c.EndDate")]
    [InlineData("LEN(c.Name)")]
    public async Task A_sort_by_something_else_goes(string sort)
    {
        var result = Union(await Merge(Ids, $"{To} ORDER BY {sort}, c.Status"));
        Assert.EndsWith("ORDER BY Status;", Sql(result));
        Assert.Contains(sort, Assert.Single(result.Notes, n => n.IsWarning).Text);
    }

    [Fact]
    public void A_star_with_a_sort_gets_ticks()
    {
        static Query AllCustomers(bool sorted)
        {
            var q = new Query();
            var table = q.Parts[0].AddTable("Shop", "dbo", "Customers", Customers, 0, 0);
            if (sorted) q.OrderBy.Add(new SortItem { Column = new ColumnRef(table, "Name") });
            return q;
        }
        var result = Union(new QueryMerge(AllCustomers(sorted: false), "Late", AllCustomers(sorted: true), "Customers"));
        Assert.Equal("SELECT c.CustomerId, c.Name, c.Status, c.EndDate FROM dbo.Customers AS c UNION ALL SELECT * FROM dbo.Customers AS c " +
                     "ORDER BY Name;", Sql(result));
    }

    // ───────────────────────────── when it is not possible ─────────────────────────────

    [Theory]
    [InlineData("SELECT TOP (5) c.CustomerId, c.Status FROM dbo.Customers AS c ORDER BY c.Status", "TOP")]
    [InlineData($"{To} ORDER BY c.Status OFFSET 5 ROWS", "OFFSET")]
    [InlineData(All + " WHERE c.Status = 1", null)] // two columns, also with different names
    [InlineData("SELECT c.CustomerId FROM dbo.Customers AS c", "1 column,")]
    [InlineData("SELECT TOP (5) c.CustomerId, c.Status FROM dbo.Customers AS c", null)] // without a sort, TOP takes the same rows
    public async Task Only_a_result_that_keeps_its_rows_gets_a_part(string to, string? reason)
    {
        var why = await WhyNot(Ids, to);
        if (reason == null) Assert.Null(why);
        else Assert.Contains(reason, why);
    }

    [Fact]
    public async Task A_step_or_an_empty_query_gets_no_part()
    {
        const string withCte = $"WITH x AS ({To}) SELECT x.CustomerId, x.Status FROM x AS x";
        Assert.Contains("only a step", await WhyNot(Ids, withCte));
        Assert.Null(await WhyNot(Ids, withCte, target: 1));
        var empty = new QueryMerge(await Open(Ids), "Late", new Query(), "new");
        Assert.NotNull(empty.WhyNoUnion(empty.Targets[0]));
    }

    // ───────────────────────────── warnings ─────────────────────────────

    [Fact]
    public async Task Types_that_do_not_fit_give_a_warning()
    {
        var merge = await Merge(Ids, All); // Status is a number, and Name is a text
        Assert.Equal(new[] { true, false }, merge.UnionColumns().Select(p => p.Fits));
        Assert.Contains("Name (nvarchar(50)) and Status (int)", Assert.Single(Union(merge).Notes, n => n.IsWarning).Text);
    }

    [Theory]
    [InlineData("UNION ALL", true)]
    [InlineData("INTERSECT", false)]
    public async Task Intersect_after_a_union_gives_a_warning(string op, bool warns)
    {
        var result = Union(await Merge(Ids, $"{To} {op} {To}"), SetOperator.Intersect);
        Assert.Equal("as Part 3", result.Place);
        Assert.Equal(warns, result.Notes.Any(n => n.IsWarning && n.Text.Contains("only with Part 2")));
    }
}
