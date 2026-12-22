using LeanSQL.Builder.JsonWriter;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The SQL of the OPENJSON writer. Each query must parse.</summary>
public class OpenJsonSqlTests
{
    private const string Orders = """
        {"orders":[{"number":"A-1042","prompts":[
          {"question":{"code":"Q4"},"answer":{"logical":true},"files":[1]}]}]}
        """;

    private static readonly string?[] Prompts = { "orders", null, "prompts" };

    private static OpenJsonQuery Query(string?[] segments, string json, string sql = "SELECT r.RequestId, r.Created, r.Payload\nFROM dbo.Requests r",
        string[]? columns = null, string[]? picked = null, string? other = null)
    {
        columns ??= new[] { "RequestId", "Created", "Payload" };
        return OpenJsonQuery.Create(SourceQuery.For(sql, 0, columns), columns.Length - 1,
            ArrayKeys.Read(other == null ? new[] { json } : new[] { json, other }, JsonPaths.Levels(segments)),
            picked == null ? KeyPick.Below() : new KeyPick(picked));
    }

    /// <summary>Writes the SQL, and makes sure that SQL Server can parse it.</summary>
    private static string Write(OpenJsonQuery q)
    {
        var sql = OpenJsonSql.Write(q);
        new TSql170Parser(initialQuotedIdentifiers: true).Parse(new System.IO.StringReader(sql), out var errors);
        Assert.True(errors.Count == 0, errors.Count == 0 ? "" : $"{errors[0].Message} (line {errors[0].Line})\n{sql}");
        return sql;
    }

    private static KeyColumn Key(OpenJsonQuery q, int level, string path) => q.Levels[level].Keys.Single(k => k.Path == path);

    [Fact]
    public void The_query_of_the_mockup()
    {
        var q = Query(Prompts, Orders);
        Key(q, 0, "$.number").Take = true;
        Assert.Equal("""
            WITH src AS (
            --Origin, query part unedited
            SELECT r.RequestId, r.Created, r.Payload
            FROM dbo.Requests r
            )
            SELECT src.RequestId, src.Created,
                   o.Number,
                   p.QuestionCode,
                   CAST(NULLIF(p.AnswerLogical, '') AS bit) AS AnswerLogical
            FROM src
            CROSS APPLY OPENJSON(src.Payload, '$.orders')
            WITH (
                Number  nvarchar(50)  '$.number',
                prompts nvarchar(max) '$.prompts' AS JSON
            ) AS o
            CROSS APPLY OPENJSON(o.prompts)
            WITH (
                QuestionCode  nvarchar(50)   '$.question.code',
                AnswerLogical nvarchar(4000) '$.answer.logical'
            ) AS p;

            """.ReplaceLineEndings("\n"), Write(q));
    }

    [Fact]
    public void Create_ticks_everything_but_lists_and_outer_keys()
    {
        var q = Query(Prompts, Orders);
        Assert.Equal(new[] { true, true, false }, q.Kept.Select(k => k.Keep));
        Assert.False(Key(q, 0, "$.number").Take);
        Assert.Equal(new[] { true, true, false }, q.Levels[1].Keys.Select(k => k.Take));
    }

    [Fact]
    public void Create_with_picked_ticks_only_those()
    {
        var q = Query(Prompts, Orders, picked: new[] { "$.files" });
        Assert.Equal(new[] { false, false, true }, q.Levels[1].Keys.Select(k => k.Take));
        Assert.Contains("Files nvarchar(max) '$.files' AS JSON", Write(q));
    }

    [Fact]
    public void Outer_apply_on_every_level()
    {
        var q = Query(Prompts, Orders);
        q.KeepEmpty = true;
        var sql = Write(q);
        Assert.Equal(3, sql.Split("OUTER APPLY").Length);
        Assert.DoesNotContain("CROSS APPLY", sql);
    }

    [Fact]
    public void Root_array_has_no_path() =>
        Assert.Contains("CROSS APPLY OPENJSON(src.Payload)\n", Write(Query(Array.Empty<string?>(), """[{"a":1}]""")));

    [Fact]
    public void Plain_values_are_read_with_the_whole_item()
    {
        var sql = Write(Query(new[] { "ids" }, """{"ids":[1,2]}"""));
        Assert.Contains("Value nvarchar(4000) '$'", sql);
        Assert.Contains("CAST(NULLIF(i.Value, '') AS int) AS Value", sql);
    }

    [Fact]
    public void Numbers_and_dates_are_read_as_text_so_that_an_empty_text_becomes_null()
    {
        var sql = Write(Query(new[] { "tests" }, """{"tests":[{"code":"A","name":"B","price":12.5,"done":"2026-12-22","note":"C","files":[1]}]}""",
            picked: new[] { "$.code", "$.name", "$.price", "$.done", "$.note", "$.files" }));
        Assert.Contains("""
                   t.Code, t.Name,
                   CAST(NULLIF(t.Price, '') AS decimal(18,2)) AS Price,
                   CAST(NULLIF(t.Done, '') AS date) AS Done,
                   t.Note, t.Files
            FROM src
            """.ReplaceLineEndings("\n"), sql);
        Assert.Contains("Price nvarchar(4000) '$.price'", sql);
        Assert.Contains("Done  nvarchar(4000) '$.done'", sql);
        Assert.Contains("Files nvarchar(max)  '$.files' AS JSON", sql);
    }

    [Fact]
    public void Array_in_an_array_uses_the_whole_item() =>
        Assert.Contains("nvarchar(max) '$' AS JSON", Write(Query(new[] { "a", null }, """{"a":[[{"x":1}]]}""")));

    [Fact]
    public void A_level_without_columns_still_reads_one_row_for_each_item()
    {
        var q = Query(Prompts, Orders);
        foreach (var key in q.Levels[1].Keys) key.Take = false;
        Assert.Contains("CROSS APPLY OPENJSON(o.prompts)\nWITH (\n    Item nvarchar(max) '$' AS JSON\n) AS p;", Write(q));
    }

    [Fact]
    public void Guard_reads_only_valid_json()
    {
        Assert.Contains("OPENJSON(CASE WHEN ISJSON(src.Payload) = 1 THEN src.Payload END, '$.orders')", Write(Query(Prompts, Orders, other: "")));
        Assert.DoesNotContain("ISJSON", Write(Query(Prompts, Orders)));
    }

    [Fact]
    public void Names_are_unique()
    {
        var q = Query(new[] { "tests" }, """{"tests":[{"id":1,"ID":2}]}""", "SELECT Id, Payload FROM R", new[] { "Id", "Payload" });
        var sql = Write(q);
        Assert.Contains("SELECT src.Id,\n       CAST(NULLIF(t.TestsId, '') AS int) AS TestsId,\n", sql);
        Assert.Contains("CAST(NULLIF(t.TestsID2, '') AS int) AS TestsID2\n", sql);
    }

    [Fact]
    public void An_empty_name_goes_back_to_its_default_and_a_long_name_is_cut()
    {
        var q = Query(Prompts, Orders);
        Key(q, 1, "$.question.code").Name = "  ";
        Key(q, 1, "$.answer.logical").Name = new string('x', 200);
        var cut = new string('x', 128);
        Assert.Contains($"p.QuestionCode,\n       CAST(NULLIF(p.{cut}, '') AS bit) AS {cut}\n", Write(q));
    }

    [Fact]
    public void Quotes_and_letters_in_a_key()
    {
        var sql = Write(Query(Array.Empty<string?>(), """[{"it's \"x\"":1,"idő":2}]"""));
        Assert.Contains("""'$."it''s \"x\""'""", sql);
        Assert.Contains("""N'$."idő"'""", sql);
    }

    [Fact]
    public void Two_levels_with_the_same_letter_get_different_aliases() =>
        Assert.Contains(") AS p2;", Write(Query(new[] { "parts", null, "pins" }, """{"parts":[{"pins":[{"a":1}]}]}""")));

    [Fact]
    public void All_parts_of_the_source_go_to_their_place()
    {
        var sql = Write(Query(Array.Empty<string?>(), """[{"a":1}]""",
            "DECLARE @n int = 1; WITH src AS (SELECT 1 AS X) SELECT s.X, s.X, @n, '[]' AS J FROM src s -- last\nORDER BY 1 OPTION (RECOMPILE)",
            new[] { "X", "X", LeanSQL.Services.ResultSet.NoColumnName, "J" }));
        Assert.StartsWith("DECLARE @n int = 1;\nWITH src AS (SELECT 1 AS X)\n, src2 (X, X2, Column3, J) AS (\n", sql);
        Assert.Contains("-- last\n)\nSELECT src2.X, src2.X2, src2.Column3,\n", sql);
        Assert.Contains("OPENJSON(src2.J)", sql);
        Assert.EndsWith(") AS i\nOPTION (RECOMPILE);\n", sql);
    }

    [Fact]
    public void A_table_called_src_does_not_become_a_recursive_cte() =>
        Assert.Contains("WITH src2 AS (", Write(Query(Array.Empty<string?>(), """[{"a":1}]""", "SELECT Payload FROM src", new[] { "Payload" })));

    [Fact]
    public void Nothing_selected_gives_a_note()
    {
        var q = Query(Prompts, Orders);
        foreach (var kept in q.Kept) kept.Keep = false;
        foreach (var key in q.Levels[1].Keys) key.Take = false;
        Assert.False(q.HasColumns);
        Assert.Equal("-- Tick at least one column.", OpenJsonSql.Write(q));
    }

    [Theory]
    [InlineData("question|code", "QuestionCode")]
    [InlineData("codeText", "CodeText")]
    [InlineData("unit price", "UnitPrice")]
    [InlineData("%", "Value")]
    public void Names_from_keys(string members, string name) => Assert.Equal(name, OpenJsonQuery.NameFor(members.Split('|')));
}
