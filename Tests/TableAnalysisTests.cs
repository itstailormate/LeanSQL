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

    private static ColumnDetail Column(string name, string type, string? baseType = null, bool max = false) =>
        new(1, name, type, true, false, null, false, null, null) { BaseType = baseType ?? type, IsMax = max };

    private static readonly ColumnDetail[] Columns = [Column("Id", "int"), Column("Valid]From", "datetime2(7)", "datetime2")];

    /// <summary>With *, the hidden columns of a temporal table are not in the sample, and then the profile fails.</summary>
    [Fact]
    public void A_sample_reads_the_rows_as_the_table_stores_them_and_names_its_columns() =>
        Assert.Equal("(SELECT TOP (@sample) [Id], [Valid]]From] FROM [dbo].[Orders] WITH (INDEX(0))) AS s",
            TableAnalysis.Source("dbo", "Orders", Columns, 100_000, hint: true));

    [Fact]
    public void A_sample_without_the_hint() =>
        Assert.Equal("(SELECT TOP (@sample) [Id], [Valid]]From] FROM [dbo].[Orders]) AS s",
            TableAnalysis.Source("dbo", "Orders", Columns, 100_000, hint: false));

    [Fact]
    public void A_type_of_the_user_over_bit_is_compared_as_a_number()
    {
        var sql = TableAnalysis.ProfileSql([Column("Active", "Flag", "bit")], "x");
        Assert.Contains("COUNT_BIG(DISTINCT [Active])", sql);
        Assert.Contains("MIN(CAST([Active] AS tinyint))", sql);
    }

    [Theory]
    [InlineData("varchar(max)", "varchar", true, true)]
    [InlineData("xml", "xml", true, false)]
    [InlineData("Place", "clr", false, false)] // a type that is written in .NET
    public void Some_columns_have_only_a_null_count(string type, string baseType, bool max, bool topValues)
    {
        var column = Column("Body", type, baseType, max);
        Assert.Equal("SELECT COUNT_BIG(*),\nSUM(CAST(CASE WHEN [Body] IS NULL THEN 1 ELSE 0 END AS bigint))\nFROM x;",
            TableAnalysis.ProfileSql([column], "x"));
        Assert.Equal(topValues, column.Comparable);
    }

    [Theory]
    [InlineData(1_000_001, null, true)]
    [InlineData(1_000_000, null, false)]
    [InlineData(50_000_000, 100_000, false)]
    public void Only_a_full_profile_of_a_large_table_needs_a_question(long rows, int? sampleRows, bool ask) =>
        Assert.Equal(ask, TableAnalysis.MustAsk(rows, sampleRows));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_whole_table_has_no_hint(bool hint) => Assert.Equal("[dbo].[Orders] AS s", TableAnalysis.Source("dbo", "Orders", Columns, null, hint));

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
