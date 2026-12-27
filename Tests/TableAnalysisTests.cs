using System.Data.Common;
using System.IO;
using LeanSQL.Services;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The SQL of "Analyze table": it runs on old servers, and a sample comes from the table and not from an index.</summary>
public class TableAnalysisTests
{
    private sealed class Refused : DbException;

    [Fact]
    public void The_catalog_SQL_is_for_SQL_Server_2014_and_later()
    {
        new TSql120Parser(initialQuotedIdentifiers: true).Parse(new StringReader(TableAnalysis.LoadSql), out var errors);
        Assert.Empty(errors);
        Assert.DoesNotContain("STRING_AGG", TableAnalysis.LoadSql); // 2017
        Assert.DoesNotContain("temporal_type", TableAnalysis.LoadSql); // 2016
    }

    [Theory]
    [InlineData("int", true)]
    [InlineData("nvarchar", true)]
    [InlineData("xml", false)]
    [InlineData("json", false)]   // SQL Server 2025 refuses COUNT(DISTINCT) and MIN for the two
    [InlineData("vector", false)]
    public void Some_types_have_no_distinct_values(string type, bool comparable) => Assert.Equal(comparable, TableAnalysis.IsComparable(type));

    [Fact]
    public void A_sample_reads_the_rows_as_the_table_stores_them() =>
        Assert.Equal("(SELECT TOP (@sample) * FROM [dbo].[Orders] WITH (INDEX(0))) AS s", TableAnalysis.Source("dbo", "Orders", 100_000, hint: true));

    [Fact]
    public void A_sample_without_the_hint() =>
        Assert.Equal("(SELECT TOP (@sample) * FROM [dbo].[Orders]) AS s", TableAnalysis.Source("dbo", "Orders", 100_000, hint: false));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_whole_table_has_no_hint(bool hint) => Assert.Equal("[dbo].[Orders] AS s", TableAnalysis.Source("dbo", "Orders", null, hint));

    [Fact]
    public async Task A_table_that_refuses_the_hint_is_read_without_it()
    {
        var tries = new List<bool>();
        var result = await TableAnalysis.WithHintAsync(100_000, hint =>
        {
            tries.Add(hint);
            return hint ? Task.FromException<int>(new Refused()) : Task.FromResult(7);
        }, canRetry: () => true);
        Assert.Equal(7, result);
        Assert.Equal(new[] { true, false }, tries);
    }

    [Theory]
    [InlineData(100_000, false)] // the user cancelled, or the connection closed
    [InlineData(null, true)]     // the full table never has the hint
    public async Task There_is_no_second_try(int? sampleRows, bool canRetry)
    {
        var tries = 0;
        await Assert.ThrowsAsync<Refused>(() => TableAnalysis.WithHintAsync(sampleRows, hint =>
        {
            tries++;
            Assert.Equal(sampleRows != null, hint);
            return Task.FromException<int>(new Refused());
        }, () => canRetry));
        Assert.Equal(1, tries);
    }
}
