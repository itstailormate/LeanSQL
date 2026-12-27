using LeanSQL.Builder;
using LeanSQL.Builder.JsonWriter;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The SQL of the JSON_VALUE writer. Each query must parse.</summary>
public class ExtractSqlTests
{
    private const string Payment = """{"shop":{"payment":{"price":49900.0,"method":"card","paymentMethods":[1]}}}""";
    private const string Source = "SELECT r.Id, r.Payload FROM dbo.Requests r";

    private static readonly string[] Members = { "shop", "payment" };

    private static ExtractQuery Query(string[] members, string json, string sql = Source, string[]? columns = null, string? other = null)
    {
        columns ??= new[] { "Id", "Payload" };
        return ExtractQuery.Create(SourceQuery.For(sql, 0, columns), columns.Length - 1,
            ObjectKeys.Read(other == null ? new[] { json } : new[] { json, other }, members), members, KeyPick.Below());
    }

    /// <summary>Writes the SQL, and makes sure that SQL Server can parse it.</summary>
    private static string Write(ExtractQuery q)
    {
        var sql = q.Write();
        new TSql170Parser(initialQuotedIdentifiers: true).Parse(new System.IO.StringReader(sql), out var errors);
        Assert.True(errors.Count == 0, errors.Count == 0 ? "" : $"{errors[0].Message} (line {errors[0].Line})\n{sql}");
        return sql;
    }

    private static KeyColumn Field(ExtractQuery q, string path) => q.Fields.Single(f => f.Path == path);

    [Fact]
    public void The_query_of_the_spec()
    {
        var q = Query(Members, Payment);
        Field(q, "$.paymentMethods").Take = true;
        Assert.Equal("""
            WITH src AS (
            --Origin, query part unedited
            SELECT r.Id, r.Payload FROM dbo.Requests r
            )
            SELECT src.Id,
                   CAST(NULLIF(JSON_VALUE(src.Payload, '$.shop.payment.price'), '') AS decimal(18,2)) AS Price,
                   JSON_VALUE(src.Payload, '$.shop.payment.method') AS Method,
                   JSON_QUERY(src.Payload, '$.shop.payment.paymentMethods') AS PaymentMethods
            FROM src;

            """.ReplaceLineEndings("\n"), Write(q));
    }

    [Fact]
    public void Become_null_uses_try_cast()
    {
        var q = Query(Members, Payment);
        q.Option.IsOn = true;
        var sql = Write(q);
        Assert.Contains("TRY_CAST(NULLIF(JSON_VALUE(src.Payload, '$.shop.payment.price'), '') AS decimal(18,2)) AS Price", sql);
        Assert.Contains("\n       JSON_VALUE(src.Payload, '$.shop.payment.method') AS Method", sql);
    }

    [Fact]
    public void A_shorter_text_type_is_cast()
    {
        var q = Query(Members, Payment);
        Field(q, "$.method").Type = "nvarchar(50)";
        Assert.Contains("CAST(JSON_VALUE(src.Payload, '$.shop.payment.method') AS nvarchar(50)) AS Method", Write(q));
    }

    [Fact]
    public void A_mixed_field_returns_the_list_or_the_value()
    {
        var sql = Write(Query(new[] { "payment" }, """{"payment":{"note":"abc"}}""", other: """{"payment":{"note":[1]}}"""));
        Assert.Contains("COALESCE(JSON_QUERY(src.Payload, '$.payment.note'), JSON_VALUE(src.Payload, '$.payment.note')) AS Note", sql);
    }

    [Fact]
    public void Bad_json_is_checked_once()
    {
        var sql = Write(Query(Members, Payment, other: ""));
        Assert.Contains("FROM src\nCROSS APPLY (VALUES (CASE WHEN ISJSON(src.Payload) = 1 THEN src.Payload END)) AS j (Json);", sql);
        Assert.Contains("JSON_VALUE(j.Json, '$.shop.payment.method')", sql);
        Assert.Equal(2, sql.Split("ISJSON").Length);
        Assert.DoesNotContain("ISJSON", Write(Query(Members, Payment)));
    }

    [Fact]
    public void Names_are_unique()
    {
        var sql = Write(Query(new[] { "payment" }, """{"payment":{"id":1,"ID":2}}"""));
        Assert.Contains("'$.payment.id'), '') AS int) AS PaymentId,", sql);
        Assert.Contains("'$.payment.ID'), '') AS int) AS PaymentID2\n", sql);
        Assert.Contains("'$.id'), '') AS int) AS JsonId\n", Write(Query(Array.Empty<string>(), """{"id":1}""")));
    }

    [Fact]
    public void Quotes_and_letters_in_a_name()
    {
        var sql = Write(Query(Array.Empty<string>(), """{"it's \"x\"":1,"idő":2}"""));
        Assert.Contains("""'$."it''s \"x\""'""", sql);
        Assert.Contains("""N'$."idő"'""", sql);
    }

    [Fact]
    public void Only_fields()
    {
        var q = Query(Members, Payment);
        foreach (var kept in q.Kept) kept.Keep = false;
        Assert.Contains(")\nSELECT CAST(NULLIF(JSON_VALUE(", Write(q));
    }

    [Fact]
    public void Option_and_variables_go_to_their_place()
    {
        const string source = "DECLARE @n int = 1; SELECT @n AS N, r.Payload FROM dbo.Requests r OPTION (RECOMPILE)";
        var sql = Write(Query(Members, Payment, source, new[] { "N", "Payload" }));
        Assert.StartsWith("DECLARE @n int = 1;\nWITH src AS (\n", sql);
        Assert.EndsWith("FROM src\nOPTION (RECOMPILE);\n", sql);
    }

    [Fact]
    public async Task A_query_with_variables_opens_in_visual_query()
    {
        const string source = "DECLARE @n int = 1; SELECT @n AS N, r.Payload FROM dbo.Requests r";
        var check = new ImportCheck(new Dictionary<string, IReadOnlyList<BuilderColumn>>
        {
            ["dbo.Requests"] = new BuilderColumn[] { new() { Name = "Payload", Type = "nvarchar(max)" } }
        });
        var (result, sql) = await check.Import(Write(Query(Members, Payment, source, new[] { "N", "Payload" })));
        Assert.Equal("@n", Assert.Single(result.Query.Variables.Items).Name);
        Assert.StartsWith("DECLARE @n int = 1;\n\nWITH src AS (\n", sql);
    }

    [Fact]
    public void Nothing_selected_gives_a_note()
    {
        var q = Query(Members, Payment);
        foreach (var kept in q.Kept) kept.Keep = false;
        foreach (var field in q.Fields) field.Take = false;
        Assert.False(q.HasColumns);
        Assert.Equal("-- Tick at least one column.", q.Write());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Opens_in_visual_query(bool badJson, bool becomeNull)
    {
        var q = Query(Members, Payment, other: badJson ? "" : null);
        q.Option.IsOn = becomeNull;
        Field(q, "$.price").Name = "My price";

        var json = badJson ? "j.Json" : "src.Payload";
        var guard = badJson ? " CROSS APPLY (VALUES (CASE WHEN ISJSON(src.Payload) = 1 THEN src.Payload END)) AS j (Json)" : "";
        var cast = becomeNull ? "TRY_CAST" : "CAST";
        var check = new ImportCheck(new Dictionary<string, IReadOnlyList<BuilderColumn>>
        {
            ["dbo.Requests"] = new BuilderColumn[] { new() { Name = "Id", Type = "int" }, new() { Name = "Payload", Type = "nvarchar(max)" } }
        });
        var result = await check.RoundTrip(Write(q),
            "WITH src AS ( SELECT r.Id, r.Payload FROM dbo.Requests AS r ) " +
            $"SELECT src.Id, {cast}(NULLIF(JSON_VALUE({json}, '$.shop.payment.price'), '') AS decimal(18,2)) AS [My price], " +
            $"JSON_VALUE({json}, '$.shop.payment.method') AS Method FROM src AS src{guard};");

        Assert.Empty(result.Notes);
        Assert.False(result.Query.Parts[0].IsRaw);
        Assert.Equal(3, result.Query.Parts[0].Outputs.Count);
    }
}
