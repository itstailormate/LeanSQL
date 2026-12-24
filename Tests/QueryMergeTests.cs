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
    internal static readonly BuilderColumn[] Customers =
        { Col("CustomerId", key: true), Col("Name", "nvarchar(50)"), Col("Status"), Col("EndDate", "date") };

    internal static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = Orders,
        ["dbo.Customers"] = Customers
    });

    internal const string PerCustomer = "SELECT o.CustomerId, COUNT(o.Id) AS N FROM dbo.Orders AS o GROUP BY o.CustomerId";
    internal const string All = "SELECT c.CustomerId, c.Name FROM dbo.Customers AS c";
    private const string Late = "Late AS ( " + PerCustomer + " )";
    private const string Joined = "LEFT JOIN Late AS l ON l.CustomerId = c.CustomerId";

    internal static async Task<Query> Open(string sql) => (await Check.Import(sql)).Result.Query;

    internal static async Task<QueryMerge> Merge(string from, string to) => Prepare(await Open(from), await Open(to));

    internal static QueryMerge Prepare(Query from, Query to, string title = "Late")
    {
        Assert.True(QueryMerge.TryPrepare(from, title, to, "Customers", readsOtherDatabases: true, out var merge, out var whyNot), whyNot);
        return merge!;
    }

    /// <summary>Why the query cannot go into the other one. Null if it can.</summary>
    internal static string? Refusal(Query from, Query to, bool readsOtherDatabases = true) =>
        QueryMerge.TryPrepare(from, "Late", to, "Customers", readsOtherDatabases, out _, out var whyNot) ? null : whyNot;

    /// <summary>The result with the suggested join, and with all other columns (or the given ones).</summary>
    private static MergeResult Apply(QueryMerge merge, QueryBlock? target = null, string[]? show = null, bool isCte = true)
    {
        var use = isCte ? merge.Cte : merge.Subselect;
        target ??= merge.Targets[^1];
        var pairs = use.SuggestedPairs(target);
        show ??= merge.Columns.Select(c => c.Name).Where(n => pairs.All(p => p.Column != n)).ToArray();
        var result = use.Apply(new SourceChoices(target, "Late", JoinKind.Left, pairs, show));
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
        var result = Apply(Prepare(from, to));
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
        var result = Apply(Prepare(from, to), show: new[] { "Tags" });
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
        var merge = Prepare(from, to);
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
        var longTitle = Prepare(await Open(PerCustomer), await Open(All), title: new string('a', 200));
        Assert.Null(longTitle.NameProblem(longTitle.SuggestedName()));
        Assert.Equal("Query", Prepare(await Open(PerCustomer), await Open(All), title: "!?").SuggestedName());
    }

    [Fact]
    public async Task A_text_does_not_become_a_variable()
    {
        var from = await Open(PerCustomer);
        from.Parts[0].Filters.Add(new ColumnCondition { Left = new ColumnRef(from.Parts[0].Tables[0], "Tags"), Value = "@co" });
        var to = await Open($"DECLARE @co nvarchar(20) = N'x'; {All} WHERE c.Name = @co");
        Assert.Contains("@co", Refusal(from, to));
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

    [Fact]
    public async Task For_json_cannot_come_along() =>
        Assert.Contains("FOR JSON PATH", Refusal(await Open("SELECT o.Id FROM dbo.Orders AS o FOR JSON PATH"), await Open(All)));

    [Fact]
    public async Task An_empty_query_is_refused() =>
        Assert.Contains("no tables", Refusal(new Query(), await Open(All)));

    // ───────────────────────────── subselect, new query ─────────────────────────────

    [Fact]
    public async Task A_query_becomes_a_joined_subselect()
    {
        var result = Apply(await Merge(PerCustomer, All), isCte: false);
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
                          "SELECT a.CustomerId FROM a AS a ) AS l", Sql(Apply(merge, merge.Targets[0], isCte: false)));
    }

    [Fact]
    public async Task A_subselect_does_not_take_a_name_that_is_used()
    {
        var merge = await Merge(PerCustomer, "SELECT s.CustomerId FROM (SELECT c.CustomerId FROM dbo.Customers AS c) AS s");
        Assert.NotNull(merge.NameProblem(merge.Targets.Single(b => b.Role == BlockRole.Subquery).Name!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Each_subselect_keeps_its_own_name(bool isCte)
    {
        const string ids = "(SELECT o.CustomerId FROM dbo.Orders AS o)";
        const string isIn = "a.CustomerId IN " + ids;
        var merge = await Merge($"SELECT a.CustomerId FROM {ids} AS a WHERE {isIn} AND {isIn} AND {isIn}",
                                "SELECT s.CustomerId FROM (SELECT c.CustomerId FROM dbo.Customers AS c) AS s");
        var names = Apply(merge, isCte: isCte).Query.AllBlocks().Where(b => b.Role == BlockRole.Subquery).Select(b => b.Name).ToList();
        Assert.Equal(isCte ? 5 : 6, names.Count); // the saved positions of the boxes use these names
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Each_result_starts_from_the_original_again()
    {
        var merge = await Merge("DECLARE @n int = 1; SELECT o.CustomerId FROM dbo.Orders AS o WHERE o.Id > @n",
                                "DECLARE @n int = 2; SELECT c.CustomerId FROM dbo.Customers AS c WHERE c.Status = @n");
        var (first, second) = (Apply(merge), Apply(merge));
        var sql = Sql(second);
        Assert.Equal(sql, Sql(first));

        foreach (var variable in first.Query.Variables.Items) variable.Value = "9";
        foreach (var table in first.Query.AllBlocks().SelectMany(b => b.Tables)) table.Alias += "9";
        Assert.Equal(sql, Sql(second));
        Assert.Equal(sql, Sql(Apply(merge)));
    }

    [Fact]
    public async Task An_empty_query_gets_the_database_and_the_columns()
    {
        var from = await Open($"DECLARE @n int = 1; {PerCustomer.Replace("GROUP", "WHERE o.Id > @n GROUP")}");
        var merge = Prepare(from, new Query());
        var result = Apply(merge);
        Assert.Equal("Shop", result.Query.Database);
        Assert.StartsWith("DECLARE @n int = 1; WITH Late AS (", Sql(result));
        Assert.EndsWith("SELECT l.CustomerId, l.N FROM Late AS l;", Sql(result));
        Assert.Empty(result.Notes);
    }

    // ───────────────────────────── two databases ─────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tables_of_a_different_database_get_its_name(bool isCte)
    {
        var (from, to) = (await Open(PerCustomer), await Open(All));
        from.MoveTo("Other");
        var result = Apply(Prepare(from, to), isCte: isCte);
        Assert.Equal("Shop", result.Query.Database);
        Assert.Contains("FROM Other.dbo.Orders AS o", Sql(result));
        Assert.Contains("FROM dbo.Customers AS c", Sql(result));
        Assert.Contains("Other", Assert.Single(result.Notes).Text);
    }

    [Fact]
    public async Task Azure_sql_database_cannot_read_two_databases()
    {
        var (from, to) = (await Open(PerCustomer), await Open(All));
        Assert.Null(Refusal(from, to, readsOtherDatabases: false));
        from.MoveTo("Other");
        Assert.Contains("Azure", Refusal(from, to, readsOtherDatabases: false));
    }

    [Fact]
    public async Task Built_in_functions_do_not_need_a_database()
    {
        var from = await Open("SELECT o.CustomerId, s.value FROM dbo.Orders AS o CROSS APPLY STRING_SPLIT(o.Tags, ',') AS s " +
                              "WHERE LEN(o.Tags) + 1 > 5");
        from.MoveTo("Other");
        Assert.Null(Refusal(from, await Open(All)));
    }

    // ───────────────────────────── join and rows ─────────────────────────────

    [Fact]
    public async Task Only_the_key_is_suggested_for_a_join()
    {
        var merge = await Merge("SELECT o.EndDate, o.Status, o.Id, o.CustomerId FROM dbo.Orders AS o", All);
        Assert.Equal("CustomerId", Assert.Single(merge.Cte.SuggestedPairs(merge.Targets[0])).Column);
        Assert.Contains(Apply(merge).Notes, n => n.IsWarning && n.Text.Contains("repeat")); // a customer can have many orders
    }

    [Fact]
    public async Task All_group_columns_are_suggested_together()
    {
        var merge = await Merge("SELECT o.CustomerId, o.EndDate, COUNT(o.Id) AS N FROM dbo.Orders AS o GROUP BY o.CustomerId, o.EndDate", All);
        Assert.Equal(new[] { "CustomerId", "EndDate" }, merge.Cte.SuggestedPairs(merge.Targets[0]).Select(p => p.Column));
        Assert.Empty(Apply(merge).Notes);
    }

    [Fact]
    public async Task Without_a_join_there_is_a_warning()
    {
        var merge = await Merge(PerCustomer, All);
        var result = merge.Cte.Apply(new SourceChoices(merge.Targets[0], "Late", JoinKind.Left, Array.Empty<JoinPair>(), new[] { "N" }));
        Assert.Contains("CROSS JOIN Late AS l", Sql(result));
        Assert.True(Assert.Single(result.Notes).IsWarning);
    }

    [Fact]
    public async Task A_part_of_a_union_cannot_get_more_columns()
    {
        var merge = await Merge(PerCustomer, $"{All} UNION ALL {All}");
        Assert.NotNull(merge.Cte.FixedColumns(merge.Targets[0]));
        Assert.Contains(Apply(merge, merge.Targets[0]).Notes, n => n.IsWarning && n.Text.Contains("UNION"));
        Assert.Empty(Apply(merge, merge.Targets[0], Array.Empty<string>()).Notes);
    }
}
