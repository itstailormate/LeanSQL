using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.JsonWriter;
using LeanSQL.Services;
using LeanSQL.Views.Editing;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>
/// Scripts with thousands of parts, for example made in Excel. The parser goes one level deeper for each part. A stack that is too
/// small ends the full test run, not only the test.
/// </summary>
public class LongScriptTests
{
    private static string Union(int parts) => string.Concat(Enumerable.Repeat("SELECT 1 AS n UNION ALL\n", parts - 1)) + "SELECT 1 AS n";

    private static string Or(int parts) =>
        "SELECT Id FROM dbo.Orders WHERE Id = 1" + string.Concat(Enumerable.Range(2, parts - 1).Select(i => $"\n OR Id = {i}"));

    private static string Brackets(int levels) => "SELECT " + new string('(', levels) + "1" + new string(')', levels) + " AS n";

    private static string Nested(string before, string after, int levels) =>
        string.Concat(Enumerable.Repeat(before, levels)) + "1" + string.Concat(Enumerable.Repeat(after, levels));

    /// <summary>Queries that go deeper on a side that is not the first one, or without a chain.</summary>
    public static TheoryData<string, string> Deep => new()
    {
        { "SELECT ", Nested("REPLACE(", ", 'a', 'b')", 8_000) + " AS n" },
        { "SELECT ", Nested("1 + (", ")", 8_000) + " AS n" },
        { "SELECT ", Nested("CASE WHEN 1 = 2 THEN 0 ELSE ", " END", 8_000) + " AS n" },
        { "SELECT ", Nested("(SELECT ", ")", 3_000) + " AS n" },
        { "SELECT 1 AS n WHERE 1 = ", Nested("1 OR (1 = ", ")", 8_000) },
        { "SELECT * FROM ", Nested("(SELECT * FROM ", ") AS t", 3_000).Replace("1", "dbo.Orders") }
    };

    private static Task<List<Issue>> Check(string sql) => SmartAssistCheck.CheckAsync(sql, "SalesDb",
        _ => Task.FromResult<List<Metadata.ObjectInfo>?>(new List<Metadata.ObjectInfo> { new("dbo", "Orders") }),
        (_, _, _) => Task.FromResult(new List<Metadata.ColumnInfo> { new("Id", "int", false, false, false) }),
        new CheckOptions(Syntax: true, Names: true, Ignored: new HashSet<string>()));

    private static Task<ImportResult> Import(string sql) =>
        SqlImport.ImportAsync(sql, "SalesDb", (_, _, _) => Task.FromResult<IReadOnlyList<BuilderColumn>?>(null));

    [Fact]
    public async Task SmartAssist_reads_a_long_UNION() => Assert.Empty(await Check(Union(20_000)));

    [Fact]
    public async Task SmartAssist_reads_a_long_OR() => Assert.Empty(await Check(Or(20_000)));

    [Fact]
    public async Task SmartAssist_reads_deep_brackets() => Assert.Empty(await Check(Brackets(5_000)));

    [Fact]
    public async Task SmartAssist_does_not_check_a_text_of_more_than_2_million_characters() =>
        Assert.Empty(await Check("SELECT FROM WHERE " + new string(' ', 2_000_000)));

    [Fact]
    public void Autocomplete_reads_a_long_subselect() => Assert.Equal("n", Assert.Single(DerivedTables.SelectItems(Union(20_000))!).Name);

    [Fact]
    public void A_query_opens_from_a_script_that_also_has_a_long_query()
    {
        var script = "SELECT 7 AS wanted;\n" + Union(20_000);
        Assert.Equal("SELECT 7 AS wanted;", SqlImport.QueryAt(script, 0, 0).Sql);
        Assert.Equal("SELECT 7 AS wanted;", SqlImport.QueryAt(script, 0, 19).Sql);
    }

    [Fact]
    public async Task Visual_Query_gives_a_reason_for_a_query_that_is_too_long()
    {
        foreach (var sql in new[] { Union(20_000), Or(20_000), Brackets(5_000), Union(1_001), Or(1_001) })
            Assert.Equal("This query is too long for Visual Query.", (await Assert.ThrowsAsync<ImportException>(() => Import(sql))).Message);
    }

    [Theory, MemberData(nameof(Deep), DisableDiscoveryEnumeration = true)]
    public async Task Visual_Query_gives_a_reason_for_a_query_that_is_too_deep(string start, string rest) =>
        Assert.Equal("This query is too long for Visual Query.", (await Assert.ThrowsAsync<ImportException>(() => Import(start + rest))).Message);

    /// <summary>The app reads the tree on its normal stack. Here the stack is smaller, thus the app has some space left.</summary>
    [Theory]
    [InlineData("SELECT ", "REPLACE(", ", 'a', 'b')", 990)]
    [InlineData("SELECT ", "(SELECT ", ")", 250)]
    [InlineData("SELECT ", "CASE WHEN 1 = 2 THEN 0 ELSE ", " END", 990)]
    [InlineData("SELECT ", "(SELECT CASE WHEN 1 = 2 THEN 0 ELSE ", " END)", 250)]
    [InlineData("SELECT 1 AS n FROM dbo.Orders WHERE 1 = ", "1 AND NOT (1 = ", ")", 330)]
    [InlineData("SELECT ", "1 AS n FROM (SELECT ", ") AS t", 250)]
    [InlineData("SELECT ", "1 AS n UNION ALL (SELECT ", ")", 490)]
    [InlineData("SELECT ", "1 AS n WHERE EXISTS (SELECT ", ")", 250)]
    public void Visual_Query_reads_a_query_at_the_limit(string start, string before, string after, int levels) =>
        OpenOnSmallStack(start + Nested(before, after, levels));

    /// <summary>A UNION with an OR in its first part, and a call in a call in its first condition.</summary>
    [Fact]
    public void Visual_Query_reads_a_query_with_all_limits_together() => OpenOnSmallStack(
        $"SELECT 1 AS n FROM dbo.Orders WHERE {Nested("REPLACE(", ", 'a', 'b')", 480)} = 1" + string.Concat(Enumerable.Repeat(" OR 1 = 2", 995))
        + string.Concat(Enumerable.Repeat("\nUNION ALL SELECT 1", 995)));

    private static void OpenOnSmallStack(string sql)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { SqlGenerator.Generate(Import(sql).GetAwaiter().GetResult().Query); }
            catch (Exception ex) { error = ex; }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    [Fact]
    public void A_call_for_APPLY_that_is_too_long_gives_a_reason()
    {
        var call = $"STRING_SPLIT({string.Join(" + ", Enumerable.Repeat("'a'", 50_000))}, ',')";
        Assert.Equal("This query is too long for Visual Query.",
            Assert.Throws<ImportException>(() => SqlImport.ParseCall(call, new Query().Parts[0], null)).Message);
    }

    [Fact]
    public void A_condition_of_any_length_is_read()
    {
        var chain = string.Concat(Enumerable.Repeat("1 = 1 OR ", 50_000)) + "1 = 1";
        var query = new Query();
        foreach (var text in new[] { chain, "1 = 2" }) query.Parts[0].Filters.Add(new SqlCondition { Sql = text });
        Assert.Contains("(\n    1 = 1 OR", SqlGenerator.WhereText(query, query.Parts[0]));
    }

    [Fact]
    public async Task Visual_Query_opens_1000_parts()
    {
        Assert.Equal(1_000, (await Import(Union(1_000))).Query.AllBlocks().Count());
        await Import(Or(1_000));
    }

    [Fact]
    public void The_columns_of_a_long_SELECT_that_stays_as_written() =>
        Assert.Equal("n", Assert.Single(SqlImport.ColumnNamesOf(Union(20_000))!).Name);

    [Fact]
    public void The_JSON_writer_reads_a_long_query() =>
        Assert.Equal(new[] { "Id" }, SourceQuery.For(Or(20_000), 0, new[] { "Id" }).Columns);
}
