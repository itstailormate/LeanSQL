using LeanSQL.Builder.Import;
using LeanSQL.Builder.JsonWriter;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The query that gave a result, and its parts for a CTE.</summary>
public class SourceQueryTests
{
    private static SourceQuery For(string batch, int index, params string[] columns) => SourceQuery.For(batch, index, columns);

    private static string Reason(string batch, int index, params string[] columns) =>
        Assert.Throws<ImportException>(() => For(batch, index, columns)).Message;

    [Fact]
    public void Plain_select_is_unchanged()
    {
        var q = For("SELECT Id, Payload FROM dbo.R;", 0, "Id", "Payload");
        Assert.Equal("SELECT Id, Payload FROM dbo.R", q.Body);
        Assert.Equal(("", "", ""), (q.Prologue, q.Ctes, q.Option));
        Assert.Empty(q.Notes);
        Assert.False(q.NeedsColumnList);
        Assert.False(q.UsesTempTable);
    }

    [Fact]
    public void Second_select_of_a_batch() =>
        Assert.Equal("SELECT Id FROM dbo.R", For("SELECT 1 AS A; DECLARE @x int = 1; SELECT Id FROM dbo.R", 1, "Id").Body);

    [Theory]
    [InlineData("DECLARE @x int; SELECT @x = 1; SELECT Id FROM R")]
    [InlineData("SELECT Id INTO #t FROM S; SELECT Id FROM R")]
    [InlineData("UPDATE R SET Id = 1; SELECT Id FROM R")]
    [InlineData("SET NOCOUNT ON; USE Shop; SELECT Id FROM R")]
    public void Statements_without_rows_do_not_count(string batch) => Assert.Equal("SELECT Id FROM R", For(batch, 0, "Id").Body);

    [Fact]
    public void Output_of_an_update_counts() =>
        Assert.Equal("SELECT Id FROM R", For("UPDATE R SET Id = 1 OUTPUT inserted.Id; SELECT Id FROM R", 1, "Id").Body);

    [Fact]
    public void Exec_before_it_is_refused()
    {
        Assert.Contains("can't tell which query", Reason("EXEC p; SELECT Id FROM R", 1, "Id"));
        Assert.Equal("SELECT Id FROM R", For("SELECT Id FROM R; EXEC p", 0, "Id").Body);
    }

    [Fact]
    public void If_before_it_is_refused() => Assert.Contains("can't tell which query", Reason("IF 1 = 1 SELECT 1 AS A; SELECT Id FROM R", 1, "Id"));

    [Fact]
    public void Columns_that_do_not_match_are_refused() => Assert.Contains("can't tell which query", Reason("SELECT Id FROM R", 0, "Other"));

    [Theory]
    [InlineData("SELECT Id, COUNT(*) FROM R GROUP BY Id", "Name|(No column name)")]
    [InlineData("SELECT *, 1 AS N FROM R", "Id|M")]
    [InlineData("SELECT Id, * FROM R", "Name|Id")]
    [InlineData("SELECT Id, Name FROM R", "Id")]
    public void A_column_that_does_not_agree_is_refused(string sql, string columns) =>
        Assert.Contains("can't tell which query", Reason(sql, 0, columns.Split('|')));

    [Theory]
    [InlineData("SELECT Id, COUNT(*) FROM R GROUP BY Id", "Id|(No column name)")]
    [InlineData("SELECT (Id), Name COLLATE Latin1_General_CI_AS FROM R", "Id|(No column name)")]
    [InlineData("SELECT *, 1 AS N FROM R", "Id|Name|N")]
    [InlineData("SELECT r.*, s.* FROM R r CROSS JOIN S s", "Id|Name|Id")]
    public void Columns_that_can_agree_are_accepted(string sql, string columns) => Assert.Equal(sql, For(sql, 0, columns.Split('|')).Body);

    [Fact]
    public void More_results_than_queries_is_refused()
    {
        // A trigger of T returned a result too. Thus, result 1 is from the first SELECT, not from the second.
        const string batch = "UPDATE T SET A = 1; SELECT Id FROM R; SELECT Id FROM S";
        Assert.Contains("can't tell which query", Assert.Throws<ImportException>(() => SourceQuery.For(batch, 1, new[] { "Id" }, total: 3)).Message);
        Assert.Equal("SELECT Id FROM S", SourceQuery.For(batch, 1, new[] { "Id" }, total: 2).Body);
    }

    /// <summary>An error in the first SELECT can remove its result. Then result 0 is from the second one.</summary>
    [Fact]
    public void Fewer_results_than_queries_is_refused() =>
        Assert.Contains("can't tell which query",
            Assert.Throws<ImportException>(() => SourceQuery.For("SELECT Id FROM R; SELECT Id FROM S", 0, new[] { "Id" }, total: 1)).Message);

    [Theory]
    [InlineData("DECLARE @id int; INSERT T (A) VALUES (1); SET @id = SCOPE_IDENTITY(); SELECT Id FROM T WHERE Id = @id")]
    [InlineData("DECLARE @n int; UPDATE T SET A = 1; SET @n = @@ROWCOUNT; SELECT Id FROM T WHERE Id = @n")]
    [InlineData("DECLARE @x int; UPDATE T SET @x = A = A + 1; SELECT Id FROM T WHERE Id = @x")]
    public void A_query_that_depends_on_an_earlier_statement_is_refused(string batch) =>
        Assert.Contains("depends on what an earlier statement", Reason(batch, 0, "Id"));

    [Fact]
    public void Procedure_result() => Assert.Contains("stored procedure", Reason("EXEC p", 0, "Id"));

    [Fact]
    public void For_json_and_table_variable_are_refused()
    {
        Assert.Contains("FOR JSON", Reason("SELECT Id FROM R FOR JSON PATH", 0, "JSON_F52E2B61-18A1-11d1-B105-00805F49916B"));
        Assert.Contains("table variable", Reason("DECLARE @t TABLE (Id int); SELECT Id FROM @t", 0, "Id"));
    }

    [Fact]
    public void Order_by_goes_without_top()
    {
        var q = For("SELECT Id FROM R ORDER BY Id DESC, Name;", 0, "Id");
        Assert.Equal("SELECT Id FROM R", q.Body);
        Assert.Contains("ORDER BY", Assert.Single(q.Notes));
    }

    [Theory]
    [InlineData("SELECT TOP (5) Id FROM R ORDER BY Id")]
    [InlineData("SELECT Id FROM R ORDER BY Id OFFSET 5 ROWS FETCH NEXT 5 ROWS ONLY")]
    public void Order_by_stays_with_top_or_offset(string sql)
    {
        var q = For(sql, 0, "Id");
        Assert.Equal(sql, q.Body);
        Assert.Contains("different order", Assert.Single(q.Notes));
    }

    [Fact]
    public void Order_by_in_a_window_is_not_the_order_of_the_query()
    {
        const string sql = "SELECT Id, ROW_NUMBER() OVER (ORDER BY Id) AS N FROM R";
        var q = For(sql, 0, "Id", "N");
        Assert.Equal(sql, q.Body);
        Assert.Empty(q.Notes);
    }

    [Theory]
    [InlineData("SET ROWCOUNT 10; SELECT Id FROM R", true)]
    [InlineData("SET ROWCOUNT 10; SET ROWCOUNT 0; SELECT Id FROM R", false)]
    [InlineData("SELECT Id FROM R; SET ROWCOUNT 10", false)]
    public void Set_rowcount_before_the_query_gives_a_note(string batch, bool note) =>
        Assert.Equal(note, For(batch, 0, "Id").Notes.Any(n => n.StartsWith("SET ROWCOUNT")));

    [Fact]
    public void Order_by_of_a_union_goes() =>
        Assert.Equal("SELECT Id FROM R UNION ALL SELECT Id FROM S", For("SELECT Id FROM R UNION ALL SELECT Id FROM S ORDER BY Id", 0, "Id").Body);

    [Fact]
    public void Own_ctes()
    {
        var q = For("WITH a AS (SELECT 1 AS X) SELECT X FROM a", 0, "X");
        Assert.Equal("a AS (SELECT 1 AS X)", q.Ctes);
        Assert.Equal(new[] { "a" }, q.TakenNames);
        Assert.Equal("SELECT X FROM a", q.Body);
        Assert.Single(q.Notes);
    }

    [Fact]
    public void Option_moves_out()
    {
        var q = For("SELECT Id FROM R ORDER BY Id OPTION (MAXRECURSION 0);", 0, "Id");
        Assert.Equal("OPTION (MAXRECURSION 0)", q.Option);
        Assert.Equal("SELECT Id FROM R", q.Body);
        Assert.Equal(2, q.Notes.Count);
    }

    [Fact]
    public void Repeated_and_missing_names()
    {
        var q = For("SELECT a.Id, b.id, 1 FROM R a JOIN S b ON b.Id = a.Id", 0, "Id", "id", ResultSet.NoColumnName);
        Assert.Equal(new[] { "Id", "id2", "Column3" }, q.Columns);
        Assert.True(q.NeedsColumnList);
        Assert.Contains("id2, Column3", Assert.Single(q.Notes));
    }

    [Fact]
    public void Variables_come_along()
    {
        var q = For("DECLARE @d date; SET @d = '2026-01-01'; SELECT Id FROM R WHERE D > @d", 0, "Id");
        Assert.Equal("DECLARE @d date;\nSET @d = '2026-01-01';", q.Prologue);
        Assert.Equal("", For("DECLARE @d date; SELECT Id FROM R", 0, "Id").Prologue);
    }

    [Fact]
    public void Temp_table()
    {
        Assert.True(For("SELECT Id FROM #r", 0, "Id").UsesTempTable);
        Assert.False(For("SELECT Id FROM ##r", 0, "Id").UsesTempTable);
    }

    [Fact]
    public void Comments_and_text_on_several_lines_are_kept()
    {
        const string sql = "SELECT Id, -- the OPTION and ORDER BY of a comment\n       'two\n  lines; ORDER BY' AS T\nFROM R /* end */ WHERE 1 = 1";
        Assert.Equal(sql, For(sql + "\n;", 0, "Id", "T").Body);
    }
}
