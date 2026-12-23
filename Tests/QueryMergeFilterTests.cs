using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.Merge;
using Xunit;
using static LeanSQL.Tests.ImportCheck;
using static LeanSQL.Tests.QueryMergeTests;

namespace LeanSQL.Tests;

/// <summary>A query filters a different one: "column IN (the query)", or NOT IN.</summary>
public class QueryMergeFilterTests
{
    private const string InLate = "IN ( SELECT l.CustomerId FROM ( " + PerCustomer + " ) AS l )";
    private const string NotInLate = "NOT IN ( SELECT l.CustomerId FROM ( " + PerCustomer + " ) AS l WHERE l.CustomerId IS NOT NULL )";

    /// <summary>The filter with the suggested columns.</summary>
    private static MergeResult Filter(QueryMerge merge, QueryBlock? target = null, bool not = false)
    {
        Assert.Null(merge.WhyNot);
        target ??= merge.Targets[^1];
        Assert.Null(merge.WhyNoFilter(target));
        var pair = Assert.IsType<JoinPair>(merge.SuggestedFilter(target));
        var result = merge.ApplyFilter(new FilterChoices(target, "Late", pair, not));
        SqlImport.Parse(SqlGenerator.Generate(result.Query)); // throws if it is not valid
        return result;
    }

    private static string Sql(MergeResult result) => Flat(SqlGenerator.Generate(result.Query));

    // ───────────────────────────── the condition ─────────────────────────────

    [Fact]
    public async Task Is_in_adds_one_condition_and_nothing_else()
    {
        var (from, to) = (await Open(PerCustomer), await Open(All));
        var before = (SqlGenerator.Generate(from), SqlGenerator.Generate(to));
        var result = Filter(new QueryMerge(from, "Late", to, "Customers"));
        Assert.Equal($"{All} WHERE c.CustomerId {InLate};", Sql(result));
        Assert.Empty(result.Notes);
        Assert.Equal(before, (SqlGenerator.Generate(from), SqlGenerator.Generate(to)));
    }

    [Fact]
    public async Task Is_not_in_leaves_out_null()
    {
        var result = Filter(await Merge(PerCustomer, All), not: true);
        Assert.Equal($"{All} WHERE c.CustomerId {NotInLate};", Sql(result));
        Assert.Contains("NULL", Assert.Single(result.Notes).Text); // the key of Customers is never NULL, thus there is no second note
    }

    [Fact]
    public async Task Is_not_in_warns_if_the_column_can_be_null()
    {
        var result = Filter(await Merge(PerCustomer, "SELECT o.Id FROM dbo.Orders AS o"), not: true);
        Assert.Contains("o.CustomerId is empty", Assert.Single(result.Notes, n => n.IsWarning).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_result_opens_again_as_the_same_query(bool not)
    {
        var sql = SqlGenerator.Generate(Filter(await Merge(PerCustomer, All), not: not).Query);
        Assert.Equal(sql, (await Check.Import(sql)).Sql);
    }

    [Fact]
    public async Task The_query_is_in_its_own_subselect()
    {
        var result = Filter(await Merge(PerCustomer, All));
        var list = Assert.IsType<SubqueryCondition>(Assert.Single(result.Block.Filters)).Subquery;
        Assert.Equal("Late list", list.Name);
        Assert.Same(result.Box, Assert.Single(list.Tables));
        Assert.Equal("Late", result.Box.Block!.Name);
        Assert.DoesNotContain(result.Box, result.Block.Tables);
    }

    // ───────────────────────────── the other filters ─────────────────────────────

    [Theory]
    [InlineData("c.Status = 1 OR c.Status = 2")]
    [InlineData("c.Status = 1 OR c.Status = 2 AND c.CustomerId > 3")]
    [InlineData("c.Status = 1 AND c.CustomerId > 3 OR c.Status = 2")]
    public async Task Filters_with_or_get_brackets(string filters)
    {
        var result = Filter(await Merge(PerCustomer, $"{All} WHERE {filters}"));
        Assert.Contains($"WHERE ( {filters} ) AND c.CustomerId {InLate}", Sql(result));
        Assert.Contains("brackets", Assert.Single(result.Notes).Text);
    }

    [Theory]
    [InlineData("c.Status = 1 AND c.CustomerId > 3", 3)]
    [InlineData("(c.Status = 1 OR c.Status = 2) AND c.CustomerId > 3", 3)]
    [InlineData("(c.Status = 1 OR c.Status = 2)", 2)]
    public async Task Other_filters_stay_as_they_are(string filters, int count)
    {
        var result = Filter(await Merge(PerCustomer, $"{All} WHERE {filters}"));
        Assert.Equal(count, result.Block.Filters.Count);
        Assert.Empty(result.Notes);
    }

    [Fact]
    public async Task An_or_in_typed_sql_also_gets_brackets()
    {
        var to = await Open(All);
        to.Parts[0].Filters.Add(new SqlCondition { Sql = "c.Status = 1 OR c.Status = 2 -- both" });
        var sql = SqlGenerator.Generate(Filter(new QueryMerge(await Open(PerCustomer), "Late", to, "Customers")).Query);
        var again = (await Check.Import(sql)).Result.Query;
        Assert.Equal(2, again.Parts[0].Filters.Count); // the comment did not hide the bracket after it
        Assert.All(again.Parts[0].Filters, f => Assert.Equal("AND", f.Connector));
    }

    // ───────────────────────────── where it goes ─────────────────────────────

    [Fact]
    public async Task The_ctes_of_the_filter_go_before_the_cte_that_gets_it()
    {
        var merge = await Merge("WITH a AS (SELECT o.CustomerId FROM dbo.Orders AS o) SELECT a.CustomerId FROM a AS a",
                                "WITH x AS (SELECT c.CustomerId FROM dbo.Customers AS c) SELECT x.CustomerId FROM x AS x");
        Assert.StartsWith("WITH a AS ( SELECT o.CustomerId FROM dbo.Orders AS o ), x AS ( SELECT c.CustomerId FROM dbo.Customers AS c " +
                          "WHERE c.CustomerId IN ( SELECT l.CustomerId FROM ( SELECT a.CustomerId FROM a AS a ) AS l ) )",
            Sql(Filter(merge, merge.Targets[0])));
    }

    [Fact]
    public async Task A_union_filters_as_sql_text()
    {
        const string union = "SELECT o.CustomerId FROM dbo.Orders AS o UNION SELECT c.CustomerId FROM dbo.Customers AS c";
        var result = Filter(await Merge(union, All));
        Assert.True(result.Box.Block!.IsRaw);
        Assert.EndsWith($"WHERE c.CustomerId IN ( SELECT l.CustomerId FROM ( {union} ) AS l );", Sql(result));
    }

    [Fact]
    public async Task A_filter_on_one_part_of_a_union_says_so()
    {
        var merge = await Merge(PerCustomer, $"{All} UNION ALL {All}");
        Assert.Contains("Part 1", Assert.Single(Filter(merge, merge.Targets[0]).Notes).Text);
    }

    // ───────────────────────────── the columns ─────────────────────────────

    [Theory]
    [InlineData("SELECT o.EndDate, o.Status, o.Id, o.CustomerId FROM dbo.Orders AS o", "CustomerId")]
    [InlineData("SELECT o.Status FROM dbo.Orders AS o", "Status")] // the only column
    [InlineData("SELECT o.EndDate, o.Status FROM dbo.Orders AS o", null)]
    public async Task Only_a_certain_pair_is_suggested(string from, string? column)
    {
        var merge = await Merge(from, All);
        Assert.Equal(column, merge.SuggestedFilter(merge.Targets[0])?.Column);
    }

    [Fact]
    public async Task Without_known_columns_there_is_no_filter()
    {
        var empty = new QueryMerge(await Open(PerCustomer), "Late", new Query(), "new");
        Assert.NotNull(empty.WhyNoFilter(empty.Targets[0]));

        var from = new Query();
        from.Parts[0].AddTable("Shop", "dbo", "Unknown", SourceColumns.None, 0, 0);
        var unknown = new QueryMerge(from, "Late", await Open(All), "Customers");
        Assert.Contains("Late", unknown.WhyNoFilter(unknown.Targets[0]));
    }
}
