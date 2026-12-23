using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.Merge;
using Xunit;
using static LeanSQL.Tests.ImportCheck;

namespace LeanSQL.Tests;

/// <summary>
/// A query with typed SQL goes into a different one: the names in the text get their new CTE or their database, and nothing else in the
/// text changes. A query that is not one SELECT becomes SQL text.
/// </summary>
public class QueryMergeTextTests
{
    private static BuilderColumn Col(string name, string type = "int", bool key = false) => new() { Name = name, Type = type, IsPrimaryKey = key };

    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = new[] { Col("Id", key: true), Col("CustomerId"), Col("Tags", "nvarchar(20)") },
        ["dbo.Customers"] = new[] { Col("CustomerId", key: true), Col("Name", "nvarchar(50)") }
    });

    private const string Orders = "SELECT o.CustomerId FROM dbo.Orders AS o";
    private const string All = "SELECT c.CustomerId, c.Name FROM dbo.Customers AS c";

    private static async Task<Query> Open(string sql) => (await Check.Import(sql)).Result.Query;

    /// <summary>The merged query. If <paramref name="database"/> is set, the added query runs in that database.</summary>
    private static async Task<MergeResult> Merge(string from, string to = All, string? database = null, MergeKind kind = MergeKind.Cte)
    {
        var query = await Open(from);
        if (database != null) query.MoveTo(database);
        var before = SqlGenerator.Generate(query);
        var merge = new QueryMerge(query, "Late", await Open(to), "Customers");
        Assert.Null(merge.WhyNot);
        var target = merge.Targets[^1];
        var result = merge.Apply(new MergeChoices(kind, target, "Late", JoinKind.Left, merge.SuggestedPairs(target), Array.Empty<string>()));
        SqlImport.Parse(SqlGenerator.Generate(result.Query)); // throws if it is not valid
        Assert.Equal(before, SqlGenerator.Generate(query));
        return result;
    }

    private static string Sql(MergeResult result) => Flat(SqlGenerator.Generate(result.Query));

    private static async Task<string?> WhyNot(string from, string to, string? database = null)
    {
        var query = await Open(from);
        if (database != null) query.MoveTo(database);
        return new QueryMerge(query, "Late", await Open(to), "Customers").WhyNot;
    }

    // ───────────────────────────── queries that become SQL text ─────────────────────────────

    [Theory]
    [InlineData(MergeKind.Cte)]
    [InlineData(MergeKind.Subselect)]
    public async Task A_union_becomes_sql_text_without_its_sort(MergeKind kind)
    {
        const string union = $"{Orders} UNION {Orders} WHERE o.Id > 5";
        var result = await Merge($"{union} ORDER BY CustomerId", kind: kind);
        Assert.Contains($"( {union} )", Sql(result));
        Assert.Contains("ON l.CustomerId = c.CustomerId", Sql(result));
        Assert.True(result.Box.Block!.IsRaw);
        Assert.Equal("CustomerId", Assert.Single(result.Box.Columns).Name);
        Assert.Contains(result.Notes, n => n.Text.Contains("sort"));
        Assert.Contains(result.Notes, n => n.Text.Contains("2 parts joined with UNION."));
        Assert.Contains(result.Notes, n => n.Text.Contains("repeat")); // the app cannot know that a customer is there one time
    }

    [Theory]
    [InlineData("SELECT TOP (5) o.CustomerId FROM dbo.Orders AS o ORDER BY o.Id DESC", "ORDER BY o.Id DESC )")]
    [InlineData($"{Orders} ORDER BY o.Id OFFSET 5 ROWS FETCH NEXT 5 ROWS ONLY", "FETCH NEXT 5 ROWS ONLY )")]
    [InlineData($"{Orders} UNION {Orders} ORDER BY CustomerId OFFSET 5 ROWS", "ORDER BY CustomerId OFFSET 5 ROWS )")]
    public async Task A_sort_that_selects_the_rows_stays(string from, string end)
    {
        var result = await Merge(from);
        Assert.Contains(end, Sql(result));
        Assert.DoesNotContain(result.Notes, n => n.Text.Contains("sort"));
        Assert.Contains(result.Notes, n => n.Text.Contains("SQL text"));
    }

    [Fact]
    public async Task Option_goes_and_offset_stays()
    {
        var result = await Merge($"{Orders} ORDER BY o.Id OFFSET 5 ROWS OPTION (RECOMPILE)");
        Assert.Contains("OFFSET 5 ROWS )", Sql(result));
        Assert.DoesNotContain("RECOMPILE", Sql(result));
        Assert.Contains(result.Notes, n => n.Text.StartsWith("OPTION (RECOMPILE)"));
    }

    [Fact]
    public async Task The_text_has_the_new_names()
    {
        var result = await Merge(
            $"DECLARE @n int = 1; WITH src AS ({Orders}) SELECT src.CustomerId FROM src AS src WHERE src.CustomerId > @n UNION {Orders}",
            "DECLARE @n int = 2; WITH src AS (SELECT c.CustomerId FROM dbo.Customers AS c) SELECT src.CustomerId FROM src AS src", "Other");
        Assert.Contains("Late AS ( SELECT src.CustomerId FROM src2 AS src WHERE src.CustomerId > @n2 " +
                        "UNION SELECT o.CustomerId FROM Other.dbo.Orders AS o )", Sql(result));
    }

    // ───────────────────────────── a CTE with a new name ─────────────────────────────

    private const string ToWithSrc = "WITH src AS (SELECT c.CustomerId FROM dbo.Customers AS c) SELECT src.CustomerId FROM src AS src";

    [Theory]
    // without an alias, the old name becomes the alias
    [InlineData("SELECT src.CustomerId FROM src UNION SELECT 1", "SELECT src.CustomerId FROM src2 AS src UNION SELECT 1")]
    [InlineData("SELECT x.CustomerId FROM [SRC] x WITH (NOLOCK) UNION SELECT 1", "SELECT x.CustomerId FROM src2 x WITH (NOLOCK) UNION SELECT 1")]
    [InlineData("SELECT src.CustomerId FROM src WITH (NOLOCK) UNION SELECT 1", "SELECT src.CustomerId FROM src2 AS src WITH (NOLOCK) UNION SELECT 1")]
    // only a table: not a text, a comment, a column, or a table with a schema
    [InlineData("SELECT 1 AS src /* FROM src */ FROM src UNION SELECT LEN('FROM src') FROM dbo.src",
        "SELECT 1 AS src /* FROM src */ FROM src2 AS src UNION SELECT LEN('FROM src') FROM dbo.src")]
    public async Task Typed_sql_follows_the_new_name_of_a_cte(string typed, string expected)
    {
        var result = await Merge($"WITH src AS ({Orders}), k AS ({typed}) SELECT o.CustomerId FROM k AS k CROSS JOIN dbo.Orders AS o", ToWithSrc);
        Assert.Contains($"k AS ( {expected} )", Sql(result));
    }

    [Fact]
    public async Task Conditions_and_values_follow_the_new_name_of_a_cte()
    {
        var result = await Merge($"WITH src AS ({Orders}) SELECT o.CustomerId, (SELECT COUNT(*) FROM src) AS N FROM dbo.Orders AS o " +
                                 "WHERE o.Id + 1 > (SELECT MAX(s.CustomerId) FROM src AS s) AND o.Id = (SELECT MIN(CustomerId) FROM src)", ToWithSrc);
        Assert.Contains("(SELECT COUNT(*) FROM src2 AS src) AS N", Sql(result));
        Assert.Contains("(SELECT MAX(s.CustomerId) FROM src2 AS s)", Sql(result));
        Assert.Contains("(SELECT MIN(CustomerId) FROM src2 AS src)", Sql(result));
    }

    [Fact]
    public async Task A_recursive_cte_reads_its_new_name()
    {
        var result = await Merge("WITH r AS (SELECT 1 AS N UNION ALL SELECT r.N + 1 FROM r WHERE r.N < 5) SELECT r.N FROM r AS r",
            "WITH r AS (SELECT c.CustomerId FROM dbo.Customers AS c) SELECT r.CustomerId FROM r AS r");
        Assert.Contains("r2 AS ( SELECT 1 AS N UNION ALL SELECT r.N + 1 FROM r2 AS r WHERE r.N < 5 )", Sql(result));
    }

    [Fact]
    public async Task A_table_without_a_schema_does_not_become_a_cte_of_the_target()
    {
        var result = await Merge($"{Orders} WHERE o.Id + 1 > (SELECT MAX(x.Id) FROM src AS x)", ToWithSrc);
        Assert.Contains("FROM Shop..src AS x", Sql(result));
    }

    // ───────────────────────────── a different database ─────────────────────────────

    [Theory]
    [InlineData($"{Orders} WHERE dbo.IsLate(o.Id) = 1", "Other.dbo.IsLate(o.Id) = 1")]
    [InlineData($"{Orders} WHERE dbo.STATUS_TEXT(o.Id) = 'x'", "Other.dbo.STATUS_TEXT(o.Id)")]
    [InlineData($"{Orders} WHERE dbo.Filter(o.Id) = 1", "Other.dbo.Filter(o.Id) = 1")]
    [InlineData($"{Orders} WHERE Tags.value('.', 'int') = 1", " Tags.value('.', 'int') = 1")]
    [InlineData($"{Orders} WHERE CAST(o.Tags AS sysname) + 'a' = 'x'", "CAST(o.Tags AS sysname)")]
    [InlineData($"{Orders} WHERE o.Id + 1 > (SELECT MAX(k.[RANK]) FROM CONTAINSTABLE(dbo.Docs, *, 'x') AS k)", "CONTAINSTABLE(Other.dbo.Docs, *")]
    [InlineData($"{Orders} WHERE o.Id + 1 > (SELECT MAX(x.Id) FROM dbo.Orders AS x)", "FROM Other.dbo.Orders AS x")]
    [InlineData($"{Orders} WHERE o.Id + 1 > (SELECT MAX(x.Id) FROM Orders AS x)", "FROM Other..Orders AS x")]
    [InlineData($"{Orders} WHERE o.Id + 1 > (SELECT MAX(x.Id) FROM Third.dbo.Orders AS x)", "FROM Third.dbo.Orders AS x")]
    [InlineData($"{Orders} WHERE o.Id + 1 > (SELECT MAX(dbo.Orders.Id) FROM dbo.Orders)", "(SELECT MAX(Other.dbo.Orders.Id) FROM Other.dbo.Orders)")]
    [InlineData($"{Orders} WHERE o.Tags + 'dbo.A' /* FROM dbo.B */ <> 'dbo.C'", "o.Tags + 'dbo.A' /* FROM dbo.B */ <> 'dbo.C'")]
    [InlineData("SELECT o.CustomerId, l.Price FROM dbo.Orders AS o CROSS APPLY dbo.LinesOf(o.Id) AS l (Price)",
        "CROSS APPLY Other.dbo.LinesOf(o.Id) AS l (Price)")]
    [InlineData($"DECLARE @m int; SELECT @m = MAX(x.Id) FROM dbo.Orders AS x; {Orders} WHERE o.Id = @m",
        "SELECT @m = MAX(x.Id) FROM Other.dbo.Orders AS x")]
    public async Task Typed_sql_gets_the_name_of_the_database(string from, string expected)
    {
        var result = await Merge(from, database: "Other");
        Assert.Contains(expected, Sql(result));
        Assert.Contains("FROM Other.dbo.Orders AS o", Sql(result));
        Assert.Contains("FROM dbo.Customers AS c", Sql(result));
    }

    [Fact]
    public async Task A_table_on_the_canvas_without_a_schema_gets_the_database() =>
        Assert.Contains("FROM Other..Orders AS o", Sql(await Merge("SELECT o.CustomerId FROM Orders AS o", database: "Other")));

    [Fact]
    public async Task A_name_with_special_characters_gets_brackets() =>
        Assert.Contains("[prod-dwh].dbo.IsLate(o.Id)", Sql(await Merge($"{Orders} WHERE dbo.IsLate(o.Id) = 1", database: "prod-dwh")));

    [Theory]
    [InlineData($"{Orders} WHERE o.Id = OBJECT_ID('dbo.Orders')", "OBJECT_ID")]
    [InlineData("SELECT o.CustomerId, CAST(o.Tags AS dbo.Tag) AS T FROM dbo.Orders AS o", "dbo.Tag")]
    [InlineData("SELECT o.CustomerId, CAST(o.Tags AS Tag) AS T FROM dbo.Orders AS o", "Tag")]
    [InlineData("SELECT o.CustomerId, l.Price FROM dbo.Orders AS o CROSS APPLY LinesOf(o.Id) AS l (Price)", "LinesOf")]
    [InlineData($"{Orders} WHERE o.Id + 1 > (SELECT MAX(k.[RANK]) FROM CONTAINSTABLE(Docs, *, 'x') AS k)", "Docs")]
    public async Task Sql_that_depends_on_its_database_is_refused_in_a_different_one(string from, string name)
    {
        Assert.Null(await WhyNot(from, All));
        Assert.Contains(name, await WhyNot(from, All, "Other"));
    }

    // ───────────────────────────── the end of a query ─────────────────────────────

    [Theory]
    [InlineData("", "", "", "")]
    [InlineData("OPTION (MAXDOP 1)", "", "", "OPTION (MAXDOP 1)")]
    [InlineData("-- a note\nOPTION (MAXDOP 1)", "", "", "OPTION (MAXDOP 1)")]
    [InlineData("OFFSET 5 ROWS\nFOR JSON PATH\nOPTION (MAXDOP 1)", "OFFSET 5 ROWS", "FOR JSON PATH", "OPTION (MAXDOP 1)")]
    [InlineData("OFFSET 5 ROWS OPTION (OPTIMIZE FOR UNKNOWN)", "OFFSET 5 ROWS", "", "OPTION (OPTIMIZE FOR UNKNOWN)")]
    public void The_parts_of_the_end(string suffix, string offset, string output, string option) =>
        Assert.Equal(new QueryEnd(offset, output, option), QueryEnd.Of(suffix));
}
