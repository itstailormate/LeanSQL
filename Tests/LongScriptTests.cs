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
