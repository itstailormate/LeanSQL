using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Open in Visual Query with DECLARE and SET: which statements come along, and how the variables show.</summary>
public class VariableImportTests
{
    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = new BuilderColumn[]
        {
            new() { Name = "Id", Type = "int" }, new() { Name = "Created", Type = "date" }, new() { Name = "Country", Type = "nchar(2)" }
        }
    });

    private const string Select = "SELECT o.Id FROM dbo.Orders AS o";

    /// <summary>The rows as "name type = value" (as typed), and the setup SQL after "setup:".</summary>
    private static async Task<string> Variables(string sql)
    {
        var list = (await Check.Import(sql)).Result.Query.Variables;
        var rows = list.Items.Select(v => $"{v.Name} {v.Type} = {v.Value}{(v.IsUndeclared ? " (undeclared)" : "")}");
        return string.Join(" | ", list.Setup.Length > 0 ? rows.Prepend("setup: " + list.Setup) : rows);
    }

    // ───────────────────────────── statements to rows ─────────────────────────────

    [Theory]
    [InlineData("DECLARE @a int, @b int = 2;", "@a int =  | @b int = 2")]
    [InlineData("DECLARE @x int; SET @x = 5;", "@x int = 5")]
    [InlineData("DECLARE @to date; DECLARE @from date = '2026-12-01'; SET @to = @from;", "@from date = 2026-12-01 | @to date = @from")]
    [InlineData("DECLARE @to date; DECLARE @from date = GETDATE(); SET @to = DATEADD(DAY, 1, @FROM);",
        "@from date = =GETDATE() | @to date = =DATEADD(DAY, 1, @FROM)")]
    [InlineData("DECLARE @c nchar(2) = N'HU';", "@c nchar(2) = HU")]
    [InlineData("DECLARE @c nchar(2) = 'HU';", "@c nchar(2) = 'HU'")] // without the N, the SQL is not the same
    [InlineData("DECLARE @c varchar(9) = '';", "@c varchar(9) = ''")]
    [InlineData("DECLARE @c varchar(9) = '@x';", "@c varchar(9) = '@x'")]
    [InlineData("DECLARE @c varchar(9) = 'NULL';", "@c varchar(9) = 'NULL'")]
    [InlineData("DECLARE @n int = NULL;", "@n int = NULL")]
    [InlineData("DECLARE @n int = -5;", "@n int = -5")]
    [InlineData("DECLARE @s varchar(9) = 5;", "@s varchar(9) = =5")]
    [InlineData("DECLARE @d decimal(10,3) = 1.5, @t dbo.MyType;", "@d decimal(10,3) = 1.5 | @t dbo.MyType = ")]
    public async Task Rows(string setters, string rows) => Assert.Equal(rows, await Variables($"{setters} {Select} WHERE o.Id > 1"));

    [Theory]
    [InlineData("DECLARE @a int = 1;\nDECLARE @b int = @a;\nSET @a = 2;")] // as rows, @b becomes 2
    [InlineData("DECLARE @x int = 1;\nSET @x = @x + 1;")]
    [InlineData("DECLARE @x int;\nSET @x = @x + 1;")]
    [InlineData("DECLARE @x int = 1;\nSET @x += 1;")]
    [InlineData("DECLARE @x int;\nSET @x = 1;\nSET @x = 2;")]
    [InlineData("DECLARE @x int;\nSELECT @x = MAX(Id) FROM dbo.Orders;")]
    public async Task Statements_that_rows_cannot_show_stay_as_written(string setters)
    {
        Assert.Equal("setup: " + setters, await Variables($"{setters}\n{Select}"));
        var (result, _) = await Check.Import($"{setters}\n{Select}");
        Assert.Contains("DECLARE and SET", Assert.Single(result.Notes));
    }

    [Theory]
    [InlineData("DECLARE @a date = '2026-12-01';\nDECLARE @c nchar(2) = N'HU';\nDECLARE @n int = LEN(@c) + 1;")]
    [InlineData("DECLARE @x int = 1;\nSET @x += 1;")]
    public async Task The_sql_stays_the_same(string setters)
    {
        var sql = $"{setters}\n\n{Select.Replace(" FROM", "\nFROM")};";
        var (_, generated) = await Check.Import(sql);
        Assert.Equal(sql, generated);
        Assert.Equal(sql, (await Check.Import(generated)).Sql);
    }

    // ───────────────────────────── the variables in the query ─────────────────────────────

    [Fact]
    public async Task A_variable_shows_by_its_name_in_the_pickers()
    {
        var (result, sql) = await Check.Import(
            "DECLARE @n int = 1, @c nchar(2) = N'HU'; " + Select + " WHERE o.Id IN (1, @n) AND o.Country = @c AND o.Id BETWEEN @n AND @n + 5");
        var filters = result.Query.Parts[0].Filters.Cast<ColumnCondition>().ToList();
        Assert.Equal(new[] { "1, @n", "@c", "@n" }, filters.Select(f => f.Value));
        Assert.Equal("=@n + 5", filters[2].Value2);
        Assert.Contains("WHERE o.Id IN (1, @n) AND o.Country = @c AND o.Id BETWEEN @n AND @n + 5;", ImportCheck.Flat(sql));
        Assert.Empty(result.Notes);
    }

    [Fact]
    public async Task Undeclared_variables_get_the_type_of_their_column()
    {
        var (result, _) = await Check.Import(
            "SELECT TOP (@top) o.Id FROM dbo.Orders o WHERE o.Created >= @from AND o.Country IN ('DK', @c) AND LEN(@x) > 1");
        var items = result.Query.Variables.Items;
        Assert.All(items, v => Assert.True(v.IsUndeclared));
        Assert.Equal(new[] { "@c nchar(2)", "@from date", "@top int", "@x nvarchar(100)" },
            items.Select(v => $"{v.Name} {v.Type}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_undeclared_variable_goes_before_the_value_that_uses_it()
    {
        Assert.Equal("@p nvarchar(100) =  (undeclared) | @x int = =@p + 1", await Variables($"DECLARE @x int = @p + 1; {Select} WHERE o.Id = @x"));
        Assert.Equal("setup: DECLARE @p nvarchar(100);\nDECLARE @x int = 1;\nSET @x += @p;",
            await Variables($"DECLARE @x int = 1;\nSET @x += @p; {Select} WHERE o.Id = @x"));
    }

    [Fact]
    public async Task A_rebuilt_select_knows_the_variables()
    {
        var query = (await Check.Import($"DECLARE @n int = 1; WITH a AS ({Select} UNION {Select}) SELECT a.Id FROM a")).Result.Query;
        var cte = query.Ctes[0];
        cte.RawSql = Select + " WHERE o.Id = @n AND o.Id = @other";
        await SqlImport.RebuildAsync(query, cte, "Shop", Check.Columns);
        Assert.Equal(new[] { "@n", "=@other" }, cte.Filters.Cast<ColumnCondition>().Select(f => f.Value));
    }

    // ───────────────────────────── what comes out of the script ─────────────────────────────

    /// <summary>The query at the | in the script, or the text between two |.</summary>
    private static string At(string script)
    {
        var start = script.IndexOf('|');
        script = script.Remove(start, 1);
        var end = script.IndexOf('|');
        return end < 0 ? SqlImport.QueryAt(script, start, 0) : SqlImport.QueryAt(script.Remove(end, 1), start, end - start);
    }

    private static string Reason(string script) => Assert.Throws<ImportException>(() => At(script)).Message;

    [Theory]
    [InlineData("DECLARE @x int = 1; SELECT |@x AS A;")]
    [InlineData("DECLARE @x int = 1; |SELECT @x AS A;|")]
    [InlineData("DECLARE @x int = 1; SELECT 5 AS B; |SELECT @x AS A;|")]
    [InlineData("SET NOCOUNT ON; DECL|ARE @x int = 1; SELECT @x AS A;")] // the cursor is on the DECLARE
    [InlineData("|SET NOCOUNT ON; DECLARE @x int = 1; SELECT @x AS A;|")]
    [InlineData("DECLARE @x int = 1; |PRINT 'a'; SELECT @x AS A;|")]
    [InlineData("SELECT 1 AS B\nGO\nDECLARE @x int = 1\nSELECT @x| AS A;")]
    public void The_variables_come_along(string script) => Assert.Equal("DECLARE @x int = 1;\nSELECT @x AS A", At(script).TrimEnd(';'));

    [Fact]
    public void Variables_of_a_different_batch_stay_there() =>
        Assert.Equal("SELECT @x AS A", At("DECLARE @x int = 1;\nGO\nSELECT @x| AS A"));

    [Fact]
    public void The_layout_line_comes_along()
    {
        var sql = At("SELECT 1;\nGO\n/*Created with LeanSQL*/\n-- LeanSQL layout: {}\nDECLARE @x int = 1;\n\nSELECT @x| AS A;");
        Assert.Equal("/*Created with LeanSQL*/\n-- LeanSQL layout: {}\nDECLARE @x int = 1;\nSELECT @x AS A", sql.TrimEnd(';'));
    }

    [Fact]
    public void A_selection_opens_also_if_the_other_sql_does_not_parse() =>
        Assert.Equal("SELECT @x AS A", At("DECLARE @x int = ; |SELECT @x AS A|"));

    [Fact]
    public void Two_selected_queries_are_refused_by_the_import() =>
        Assert.Equal("SELECT 1 AS A; SELECT 2 AS B;", At("|SELECT 1 AS A; SELECT 2 AS B;|"));

    [Theory]
    [InlineData("DECLARE @x int; IF 1 = 1 SET @x = 1; |SELECT @x AS A|")]
    [InlineData("DECLARE @x int; EXEC p @a = @x OUTPUT; |SELECT @x AS A|")]
    [InlineData("DECLARE @x int; EXEC @x = p; |SELECT @x AS A|")]
    [InlineData("DECLARE @x int; UPDATE T SET @x = A = A + 1; |SELECT @x AS A|")]
    [InlineData("DECLARE @x int, @y int; UPDATE T SET @y = A = A + 1; SET @x = @y; |SELECT @x AS A|")] // through @y
    [InlineData("DECLARE @x int; SET @x = @@ROWCOUNT; |SELECT @x AS A|")]
    [InlineData("|SELECT SCOPE_IDENTITY() AS A|")]
    public void A_query_that_needs_an_earlier_statement_is_refused(string script) => Assert.Contains("earlier statement", Reason(script));

    [Fact]
    public void A_table_variable_is_refused() =>
        Assert.Contains("table variable", Reason("DECLARE @t TABLE (Id int); |SELECT t.Id FROM @t AS t|"));

    [Theory]
    [InlineData("DECLARE @x int = 1, @y int; IF 1 = 1 SET @y = 1; |SELECT @x AS A|", "DECLARE @x int = 1, @y int;")]
    [InlineData("DECLARE @x int = 1, @y int; SELECT @y = COUNT(*) FROM Big; |SELECT @x AS A|", "DECLARE @x int = 1, @y int;")]
    [InlineData("DECLARE @x int = 1, @y int; SET @y = @@ROWCOUNT; |SELECT @x AS A|", "DECLARE @x int = 1, @y int;")]
    [InlineData("DECLARE @x int = 1, @y int; SET @y = 2; |SELECT @x AS A|", "DECLARE @x int = 1, @y int;\nSET @y = 2;")]
    public void Statements_for_other_variables_do_not_stop_the_query(string script, string setters) =>
        Assert.Equal(setters + "\nSELECT @x AS A", At(script));
}
