using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.Merge;
using Xunit;
using static LeanSQL.Tests.ImportCheck;

namespace LeanSQL.Tests;

/// <summary>A query is added to a different one as a CTE or a subselect. The two queries never change, and the result always parses.</summary>
public class QueryMergeTests
{
    private static BuilderColumn Col(string name, string type = "int", bool key = false) => new() { Name = name, Type = type, IsPrimaryKey = key };

    private static readonly BuilderColumn[] Orders =
        { Col("Id", key: true), Col("CustomerId"), Col("Status"), Col("EndDate", "date"), Col("Tags", "nvarchar(20)") };
    private static readonly BuilderColumn[] Customers =
        { Col("CustomerId", key: true), Col("Name", "nvarchar(50)"), Col("Status"), Col("EndDate", "date") };

    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = Orders,
        ["dbo.Customers"] = Customers
    });

    private const string PerCustomer = "SELECT o.CustomerId, COUNT(o.Id) AS N FROM dbo.Orders AS o GROUP BY o.CustomerId";
    private const string All = "SELECT c.CustomerId, c.Name FROM dbo.Customers AS c";
    private const string Late = "Late AS ( " + PerCustomer + " )";
    private const string Joined = "LEFT JOIN Late AS l ON l.CustomerId = c.CustomerId";

    private static async Task<Query> Open(string sql) => (await Check.Import(sql)).Result.Query;

    private static async Task<QueryMerge> Merge(string from, string to) => new(await Open(from), "Late", await Open(to), "Customers");

    /// <summary>The result with the suggested join, and with all other columns (or the given ones).</summary>
    private static MergeResult Apply(QueryMerge merge, QueryBlock? target = null, string[]? show = null, MergeKind kind = MergeKind.Cte)
    {
        Assert.Null(merge.WhyNot);
        target ??= merge.Targets[^1];
        var pairs = merge.SuggestedPairs(target);
        show ??= merge.Columns.Select(c => c.Name).Where(n => pairs.All(p => p.Column != n)).ToArray();
        var result = merge.Apply(new MergeChoices(kind, target, "Late", JoinKind.Left, pairs, show));
        SqlImport.Parse(SqlGenerator.Generate(result.Query)); // throws if it is not valid
        return result;
    }

    private static string Sql(MergeResult result) => Flat(SqlGenerator.Generate(result.Query));

    // ───────────────────────────── the example of the design ─────────────────────────────

    [Fact]
    public async Task A_query_becomes_a_joined_cte()
    {
        var (from, to) = (await Open(PerCustomer), await Open(All));
        var before = (SqlGenerator.Generate(from, true, true), SqlGenerator.Generate(to, true, true));
        var result = Apply(new QueryMerge(from, "Late", to, "Customers"));
        Assert.Equal($"WITH {Late} SELECT c.CustomerId, c.Name, l.N FROM dbo.Customers AS c {Joined};", Sql(result));
        Assert.Empty(result.Notes); // one row for each customer, thus nothing repeats
        Assert.Equal(before, (SqlGenerator.Generate(from, true, true), SqlGenerator.Generate(to, true, true)));
        Assert.True(result.Box.X > result.Block.Tables[0].X);
    }

    [Fact]
    public async Task In_a_cte_the_new_cte_comes_before_it()
    {
        var merge = await Merge(PerCustomer, "WITH a AS (SELECT o.Id FROM dbo.Orders AS o), x AS (SELECT c.CustomerId FROM dbo.Customers AS c) " +
                                             "SELECT x.CustomerId FROM x AS x");
        var x = merge.Targets.Single(b => b.Name == "x");
        Assert.Equal($"WITH a AS ( SELECT o.Id FROM dbo.Orders AS o ), {Late}, x AS ( SELECT c.CustomerId, l.N FROM dbo.Customers AS c {Joined} ) " +
                     "SELECT x.CustomerId FROM x AS x;", Sql(Apply(merge, x)));
    }

    [Fact]
    public void Without_ticks_the_target_keeps_its_own_columns()
    {
        var from = new Query();
        from.Parts[0].AddTable("Shop", "dbo", "Orders", Orders, 0, 0);
        var to = new Query();
        to.Parts[0].AddTable("Shop", "dbo", "Customers", Customers, 0, 0);
        var result = Apply(new QueryMerge(from, "Late", to, "Customers"), show: new[] { "Tags" });
        Assert.Contains("SELECT c.CustomerId, c.Name, c.Status, c.EndDate, l.Tags FROM", Sql(result));
        Assert.Equal("Shop", result.Query.Database);
    }

    [Fact]
    public void Columns_with_the_same_name_get_their_own_names_in_the_cte()
    {
        var from = new Query();
        from.Parts[0].AddTable("Shop", "dbo", "Orders", Orders, 0, 0);
        from.Parts[0].AddTable("Shop", "dbo", "Customers", Customers, 0, 0);
        var to = new Query();
        to.Parts[0].AddTable("Shop", "dbo", "Customers", Customers, 0, 0);
        var merge = new QueryMerge(from, "Late", to, "Customers");
        Assert.Equal(merge.Columns.Count, merge.Columns.Select(c => c.Name).Distinct().Count());
        Assert.Contains(Apply(merge).Notes, n => n.Text.Contains("same name"));
    }

    // ───────────────────────────── names ─────────────────────────────

    [Fact]
    public async Task Equal_variables_are_shared_and_others_get_a_new_name()
    {
        var merge = await Merge(
            "DECLARE @from date = '2026-01-01'; DECLARE @n int = 1; DECLARE @m int = @n; " +
            "SELECT o.CustomerId FROM dbo.Orders AS o WHERE o.EndDate > @from AND o.Status = @n AND o.Id > @m",
            "DECLARE @from date = '2026-01-01'; DECLARE @n int = 2; DECLARE @m int = @n; " +
            "SELECT c.CustomerId FROM dbo.Customers AS c WHERE c.EndDate > @from AND c.Status = @n AND c.CustomerId > @m");
        var sql = Sql(Apply(merge));
        Assert.StartsWith("DECLARE @from date = '2026-01-01'; DECLARE @n int = 2; DECLARE @m int = @n; " +
                          "DECLARE @n2 int = 1; DECLARE @m2 int = @n2; WITH", sql);
        Assert.Contains("WHERE o.EndDate > @from AND o.Status = @n2 AND o.Id > @m2", sql);
        Assert.Contains("WHERE c.EndDate > @from AND c.Status = @n AND c.CustomerId > @m", sql);
    }

    [Fact]
    public async Task Kept_declare_statements_come_together()
    {
        var merge = await Merge("DECLARE @a int = 1; SET @a = @a + 1; SELECT o.CustomerId FROM dbo.Orders AS o WHERE o.Id > @a",
                                "DECLARE @a int = 5; SET @a = @a + 1; SELECT c.CustomerId FROM dbo.Customers AS c WHERE c.Status > @a");
        var result = Apply(merge);
        Assert.Contains("SET @a2 = @a2 + 1", result.Query.Variables.Setup);
        Assert.Contains("o.Id > @a2", Sql(result));
        Assert.Contains("c.Status > @a", Sql(result));
    }

    [Fact]
    public async Task A_cte_with_the_same_name_gets_a_new_name()
    {
        var merge = await Merge("WITH src AS (SELECT o.CustomerId FROM dbo.Orders AS o) SELECT src.CustomerId FROM src AS src",
                                "WITH src AS (SELECT c.CustomerId FROM dbo.Customers AS c) SELECT src.CustomerId FROM src AS src");
        var result = Apply(merge, merge.Targets.Single(b => b.Role == BlockRole.Part));
        Assert.StartsWith("WITH src AS ( SELECT c.CustomerId FROM dbo.Customers AS c ), src2 AS ( SELECT o.CustomerId FROM dbo.Orders AS o ), " +
                          "Late AS ( SELECT src.CustomerId FROM src2 AS src ) SELECT src.CustomerId FROM src AS src LEFT JOIN Late AS l", Sql(result));
    }

    [Fact]
    public async Task A_name_must_be_free()
    {
        var merge = await Merge(PerCustomer, "WITH Late AS (SELECT c.CustomerId FROM dbo.Customers AS c) SELECT x.CustomerId FROM Late AS x");
        Assert.NotNull(merge.NameProblem("late"));
        Assert.NotNull(merge.NameProblem(" "));
        Assert.Null(merge.NameProblem("Orders 2026"));
        Assert.Equal("Late2", merge.SuggestedName());
    }

    [Fact]
    public async Task A_text_does_not_become_a_variable()
    {
        var from = await Open(PerCustomer);
        from.Parts[0].Filters.Add(new ColumnCondition { Left = new ColumnRef(from.Parts[0].Tables[0], "Tags"), Value = "@co" });
        var to = await Open($"DECLARE @co nvarchar(20) = N'x'; {All} WHERE c.Name = @co");
        Assert.Contains("@co", new QueryMerge(from, "Late", to, "Customers").WhyNot);
    }

    // ───────────────────────────── what is left out, and what cannot come along ─────────────────────────────

    [Theory]
    [InlineData(PerCustomer + " ORDER BY N DESC", "ORDER BY")]
    [InlineData(PerCustomer + " OPTION (RECOMPILE)", "OPTION (RECOMPILE)")]
    public async Task The_end_of_the_query_is_left_out_with_a_note(string from, string note)
    {
        var result = Apply(await Merge(from, All));
        Assert.Contains($"WITH {Late} SELECT", Sql(result));
        Assert.Contains(note, Assert.Single(result.Notes).Text);
        Assert.True(result.Notes[0].IsWarning);
    }

    [Theory]
    [InlineData("SELECT TOP (5) o.CustomerId FROM dbo.Orders AS o ORDER BY o.Id", "TOP")]
    [InlineData("SELECT o.Id FROM dbo.Orders AS o UNION SELECT c.CustomerId FROM dbo.Customers AS c", "UNION")]
    [InlineData("SELECT o.Id FROM dbo.Orders AS o ORDER BY o.Id OFFSET 5 ROWS", "OFFSET")]
    [InlineData("SELECT o.Id FROM dbo.Orders AS o FOR JSON PATH", "FOR JSON PATH")]
    [InlineData("WITH src AS (SELECT o.Id FROM dbo.Orders AS o), k AS (SELECT src.Id FROM src UNION SELECT 1) SELECT k.Id FROM k AS k", "src")]
    public async Task Queries_that_cannot_come_along_yet(string from, string reason)
    {
        var merge = await Merge(from, "WITH src AS (SELECT c.CustomerId FROM dbo.Customers AS c) SELECT src.CustomerId FROM src AS src");
        Assert.Contains(reason, merge.WhyNot);
    }

    [Fact]
    public async Task An_empty_query_is_refused() =>
        Assert.Contains("no tables", new QueryMerge(new Query(), "Late", await Open(All), "Customers").WhyNot);

    // ───────────────────────────── subselect, new query ─────────────────────────────

    [Fact]
    public async Task A_query_becomes_a_joined_subselect()
    {
        var result = Apply(await Merge(PerCustomer, All), kind: MergeKind.Subselect);
        Assert.Equal($"SELECT c.CustomerId, c.Name, l.N FROM dbo.Customers AS c LEFT JOIN ( {PerCustomer} ) AS l ON l.CustomerId = c.CustomerId;",
            Sql(result));
        Assert.Equal("Late", result.Box.Block!.Name);
        Assert.Same(result.Block, result.Box.Block.Parent);
    }

    [Fact]
    public async Task The_ctes_of_a_subselect_go_before_the_cte_that_gets_it()
    {
        var merge = await Merge("WITH a AS (SELECT o.CustomerId FROM dbo.Orders AS o) SELECT a.CustomerId FROM a AS a",
                                "WITH x AS (SELECT c.CustomerId FROM dbo.Customers AS c) SELECT x.CustomerId FROM x AS x");
        Assert.StartsWith("WITH a AS ( SELECT o.CustomerId FROM dbo.Orders AS o ), x AS ( SELECT c.CustomerId FROM dbo.Customers AS c LEFT JOIN ( " +
                          "SELECT a.CustomerId FROM a AS a ) AS l", Sql(Apply(merge, merge.Targets[0], kind: MergeKind.Subselect)));
    }

    [Fact]
    public async Task A_subselect_does_not_take_a_name_that_is_used()
    {
        var merge = await Merge(PerCustomer, "SELECT s.CustomerId FROM (SELECT c.CustomerId FROM dbo.Customers AS c) AS s");
        Assert.NotNull(merge.NameProblem(merge.Targets.Single(b => b.Role == BlockRole.Subquery).Name!));
    }

    [Fact]
    public async Task An_empty_query_gets_the_database_and_the_columns()
    {
        var from = await Open($"DECLARE @n int = 1; {PerCustomer.Replace("GROUP", "WHERE o.Id > @n GROUP")}");
        var merge = new QueryMerge(from, "Late", new Query(), "new");
        var result = Apply(merge);
        Assert.Equal("Shop", result.Query.Database);
        Assert.StartsWith("DECLARE @n int = 1; WITH Late AS (", Sql(result));
        Assert.EndsWith("SELECT l.CustomerId, l.N FROM Late AS l;", Sql(result));
        Assert.Empty(result.Notes);
    }

    // ───────────────────────────── two databases ─────────────────────────────

    [Theory]
    [InlineData(MergeKind.Cte)]
    [InlineData(MergeKind.Subselect)]
    public async Task Tables_of_a_different_database_get_its_name(MergeKind kind)
    {
        var (from, to) = (await Open(PerCustomer), await Open(All));
        from.MoveTo("Other");
        var result = Apply(new QueryMerge(from, "Late", to, "Customers"), kind: kind);
        Assert.Equal("Shop", result.Query.Database);
        Assert.Contains("FROM Other.dbo.Orders AS o", Sql(result));
        Assert.Contains("FROM dbo.Customers AS c", Sql(result));
        Assert.Contains("Other", Assert.Single(result.Notes).Text);
    }

    [Fact]
    public async Task Azure_sql_database_cannot_read_two_databases()
    {
        var (from, to) = (await Open(PerCustomer), await Open(All));
        Assert.Null(new QueryMerge(from, "Late", to, "Customers", readsOtherDatabases: false).WhyNot);
        from.MoveTo("Other");
        Assert.Contains("Azure", new QueryMerge(from, "Late", to, "Customers", readsOtherDatabases: false).WhyNot);
    }

    [Theory]
    [InlineData("SELECT o.CustomerId FROM dbo.Orders AS o WHERE dbo.IsLate(o.Id) = 1", "dbo.IsLate")]
    [InlineData("SELECT o.CustomerId FROM dbo.Orders AS o WHERE o.Id + 1 > (SELECT MAX(x.Id) FROM dbo.Orders AS x)", "dbo.Orders")]
    [InlineData("SELECT o.CustomerId, l.Price FROM dbo.Orders AS o CROSS APPLY dbo.LinesOf(o.Id) AS l (Price)", "dbo.LinesOf")]
    [InlineData("SELECT o.CustomerId, CAST(o.Tags AS dbo.Tag) AS T FROM dbo.Orders AS o", "dbo.Tag")]
    public async Task Sql_text_without_a_database_waits_for_a_later_version(string sql, string name)
    {
        var (from, to) = (await Open(sql), await Open(All));
        Assert.Null(new QueryMerge(from, "Late", to, "Customers").WhyNot);
        from.MoveTo("Other");
        Assert.Contains(name, new QueryMerge(from, "Late", to, "Customers").WhyNot);
    }

    [Fact]
    public async Task Built_in_functions_do_not_need_a_database()
    {
        var from = await Open("SELECT o.CustomerId, s.value FROM dbo.Orders AS o CROSS APPLY STRING_SPLIT(o.Tags, ',') AS s " +
                              "WHERE LEN(o.Tags) + 1 > 5");
        from.MoveTo("Other");
        Assert.Null(new QueryMerge(from, "Late", await Open(All), "Customers").WhyNot);
    }

    // ───────────────────────────── join and rows ─────────────────────────────

    [Fact]
    public async Task Only_the_key_is_suggested_for_a_join()
    {
        var merge = await Merge("SELECT o.EndDate, o.Status, o.Id, o.CustomerId FROM dbo.Orders AS o", All);
        Assert.Equal("CustomerId", Assert.Single(merge.SuggestedPairs(merge.Targets[0])).Column);
        Assert.Contains(Apply(merge).Notes, n => n.IsWarning && n.Text.Contains("repeat")); // a customer can have many orders
    }

    [Fact]
    public async Task All_group_columns_are_suggested_together()
    {
        var merge = await Merge("SELECT o.CustomerId, o.EndDate, COUNT(o.Id) AS N FROM dbo.Orders AS o GROUP BY o.CustomerId, o.EndDate", All);
        Assert.Equal(new[] { "CustomerId", "EndDate" }, merge.SuggestedPairs(merge.Targets[0]).Select(p => p.Column));
        Assert.Empty(Apply(merge).Notes);
    }

    [Fact]
    public async Task Without_a_join_there_is_a_warning()
    {
        var merge = await Merge(PerCustomer, All);
        var result = merge.Apply(new MergeChoices(MergeKind.Cte, merge.Targets[0], "Late", JoinKind.Left, Array.Empty<JoinPair>(), new[] { "N" }));
        Assert.Contains("CROSS JOIN Late AS l", Sql(result));
        Assert.True(Assert.Single(result.Notes).IsWarning);
    }

    [Fact]
    public async Task A_part_of_a_union_cannot_get_more_columns()
    {
        var merge = await Merge(PerCustomer, $"{All} UNION ALL {All}");
        Assert.NotNull(merge.FixedColumns(merge.Targets[0]));
        Assert.Contains(Apply(merge, merge.Targets[0]).Notes, n => n.IsWarning && n.Text.Contains("UNION"));
        Assert.Empty(Apply(merge, merge.Targets[0], Array.Empty<string>()).Notes);
    }
}
