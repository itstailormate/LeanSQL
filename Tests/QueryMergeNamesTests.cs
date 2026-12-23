using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.Merge;
using Xunit;
using static LeanSQL.Tests.ImportCheck;
using static LeanSQL.Tests.QueryMergeTests;

namespace LeanSQL.Tests;

/// <summary>The merge does not change the meaning of the target: its column names, its typed SQL and its TOP stay correct.</summary>
public class QueryMergeNamesTests
{
    private const string Ids = "SELECT o.CustomerId, o.Status FROM dbo.Orders AS o";

    private static MergeResult Add(QueryMerge merge, QueryBlock target, params string[] show)
    {
        var result = merge.Cte.Apply(new SourceChoices(target, "Late", JoinKind.Left, merge.Cte.SuggestedPairs(target), show));
        SqlImport.Parse(SqlGenerator.Generate(result.Query)); // throws if it is not valid
        return result;
    }

    private static string Sql(MergeResult result) => Flat(SqlGenerator.Generate(result.Query));

    // ───────────────────────────── columns with the same name ─────────────────────────────

    [Fact]
    public async Task The_columns_of_the_target_keep_their_names()
    {
        var merge = await Merge(Ids, "WITH src AS (SELECT c.CustomerId, c.Status FROM dbo.Customers AS c) SELECT s.Status FROM src AS s");
        var result = Add(merge, merge.Targets.Single(b => b.Name == "src"), "Status");
        Assert.Contains("SELECT c.CustomerId, c.Status, l.Status AS Status_l FROM", Sql(result));
        Assert.Contains("SELECT s.Status FROM src AS s", Sql(result));
        Assert.Contains("Status becomes Status_l", Assert.Single(result.Notes, n => n.Text.Contains("same name")).Text);
    }

    [Fact]
    public async Task A_new_name_is_free()
    {
        var merge = await Merge(Ids, "SELECT c.Status, c.Name AS Status_l FROM dbo.Customers AS c");
        Assert.Contains("l.Status AS Status_l2", Sql(Add(merge, merge.Targets[0], "Status")));
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Customers AS c")]
    [InlineData("SELECT * FROM dbo.Customers AS c UNION ALL SELECT * FROM dbo.Customers AS c")]
    public async Task A_star_does_not_show_the_new_columns(string to)
    {
        var merge = await Merge(PerCustomer, to);
        var result = Add(merge, merge.Targets[0]);
        Assert.Contains("SELECT c.CustomerId, c.Name, c.Status, c.EndDate FROM dbo.Customers AS c LEFT JOIN Late AS l", Sql(result));
        Assert.DoesNotContain(result.Notes, n => n.IsWarning);
        Assert.Contains(result.Notes, n => n.Text.Contains("(*)"));
    }

    // ───────────────────────────── typed SQL of the target ─────────────────────────────

    [Fact]
    public async Task Typed_columns_get_their_alias()
    {
        var merge = await Merge("SELECT c.CustomerId, c.Name, c.EndDate AS Year FROM dbo.Customers AS c",
            "SELECT c.CustomerId, LEN(Name) AS L, DATEADD(YEAR, 1, c.EndDate) AS Y FROM dbo.Customers AS c " +
            "WHERE LEN(Name) + 1 > (SELECT COUNT(Name) FROM dbo.Names)");
        var result = Add(merge, merge.Targets[0]);
        Assert.Contains("LEN(c.Name) AS L", Sql(result));
        Assert.Contains("DATEADD(YEAR, 1, c.EndDate)", Sql(result));
        Assert.Contains("WHERE LEN(c.Name) + 1 > (SELECT COUNT(Name) FROM dbo.Names)", Sql(result));
        Assert.Contains("c.Name", Assert.Single(result.Notes, n => n.Text.Contains("typed SQL")).Text);
    }

    [Fact]
    public async Task A_typed_method_of_a_column_gets_its_alias()
    {
        var merge = await Merge("SELECT o.CustomerId, o.Tags FROM dbo.Orders AS o",
            "SELECT o.Id FROM dbo.Orders AS o WHERE Tags.value('.', 'int') + 1 > 5");
        Assert.Contains("WHERE o.Tags.value('.', 'int') + 1 > 5", Sql(Add(merge, merge.Targets[0])));
    }

    [Fact]
    public async Task A_typed_column_that_is_not_certain_gives_a_warning()
    {
        var merge = await Merge(PerCustomer, "SELECT c.CustomerId FROM dbo.Customers AS c WHERE c.Status + 1 > N");
        Assert.Contains("uses N without an alias", Assert.Single(Add(merge, merge.Targets[0]).Notes, n => n.IsWarning).Text);
    }

    [Fact]
    public async Task The_alias_does_not_hide_a_source_that_typed_sql_reads()
    {
        const string to = "SELECT l.CustomerId FROM dbo.Customers AS l " +
                          "WHERE EXISTS (SELECT o.Id FROM dbo.Orders AS o WHERE o.Id + 1 = l.CustomerId + 1)";
        var merge = await Merge(PerCustomer, to);
        var result = Add(merge, merge.Targets.Single(b => b.Role == BlockRole.Subquery));
        Assert.Equal("l2", result.Box.Alias);
    }

    // ───────────────────────────── TOP ─────────────────────────────

    [Fact]
    public void Top_keeps_its_number_in_a_query_with_a_different_default()
    {
        var from = new Query { DefaultTop = "500" };
        from.Parts[0].AddTable("Shop", "dbo", "Customers", Customers, 0, 0);
        from.Parts[0].UseTop = true;
        var merge = Prepare(from, new Query());
        Assert.Contains("TOP (500)", Sql(Add(merge, merge.Targets[0])));
    }

    // ───────────────────────────── SQL text ─────────────────────────────

    [Theory]
    [InlineData("SELECT o.CustomerId, COUNT(*) FROM dbo.Orders AS o GROUP BY ROLLUP(o.CustomerId)", "COUNT(*) has no name")]
    [InlineData("SELECT o.Id, c.CustomerId AS id FROM dbo.Orders AS o CROSS JOIN dbo.Customers AS c GROUP BY ROLLUP(o.Id, c.CustomerId)",
        "two columns have the name id")]
    [InlineData("SELECT o.CustomerId, COUNT(*) AS N FROM dbo.Orders AS o GROUP BY ROLLUP(o.CustomerId)", null)]
    public async Task Sql_text_needs_a_name_for_each_column(string from, string? reason)
    {
        var why = Refusal(await Open(from), await Open(All));
        if (reason == null) Assert.Null(why);
        else Assert.Contains(reason, why);
    }

    [Fact]
    public async Task A_line_break_in_a_text_stays()
    {
        var merge = await Merge("SELECT o.CustomerId FROM dbo.Orders AS o WHERE o.Tags + 'a\nb' = 'x'", All);
        Assert.Contains("'a\nb'", SqlGenerator.Generate(Add(merge, merge.Targets[0]).Query));
    }

    // ───────────────────────────── variables ─────────────────────────────

    [Fact]
    public async Task A_removed_variable_does_not_become_a_text()
    {
        var from = await Open("DECLARE @a int = 1; SET @a = @a + 1; SELECT o.CustomerId FROM dbo.Orders AS o WHERE o.Id = @a");
        Assert.Contains("@a", from.Variables.Setup);
        from.Variables.Setup = "";
        Assert.Contains("@a", Refusal(from, await Open(All)));
    }
}
