using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using Xunit;
using static LeanSQL.Tests.ApplySamples;
using static LeanSQL.Tests.ImportCheck;

namespace LeanSQL.Tests;

/// <summary>SQL with APPLY → builder → SQL, and a new import of that SQL.</summary>
public class ApplyImportTests
{
    private static readonly Dictionary<string, IReadOnlyList<BuilderColumn>> Catalog = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = new[] { Col("Id"), Col("CustomerId"), Col("Total", "decimal(18,2)"), Col("Tags", "nvarchar(200)") },
        ["dbo.Customers"] = new[] { Col("Id"), Col("Name", "nvarchar(50)") },
        ["dbo.Lines"] = new[] { Col("Id"), Col("OrderId"), Col("Price", "decimal(18,2)") },
        ["dbo.Requests"] = new[] { Col("RequestId"), Col("Created", "datetime2(7)"), Col("Payload", "nvarchar(max)") },
        ["dbo.LinesOf"] = new[] { Col("LineId"), Col("Price", "money") } // a table function
    };

    private static readonly ImportCheck Check = new(Catalog);

    private static Task<IReadOnlyList<BuilderColumn>?> Columns(string database, string schema, string table) =>
        Check.Columns(database, schema, table);

    private static Task<(ImportResult Result, string Sql)> Import(string sql) => Check.Import(sql);

    private static Task<ImportResult> AssertRoundTrip(string sql, string expected) => Check.RoundTrip(sql, expected);

    private static string Names(BuilderTable table) => string.Join(", ", table.Columns.Select(c => $"{c.Name} {c.Type}".Trim()));

    private static BuilderTable Source(ImportResult result, string alias) => result.Query.Parts[0].Tables.Single(t => t.Alias == alias);

    // ───────────────────────────── function calls ─────────────────────────────

    [Fact]
    public async Task The_query_of_the_openjson_writer()
    {
        var result = await AssertRoundTrip(
            """
            WITH src AS (
            --Origin, query part unedited
            SELECT r.RequestId, r.Created, r.Payload
            FROM dbo.Requests r
            )
            SELECT src.RequestId, src.Created,
                   o.Number,
                   p.QuestionCode, p.AnswerLogical
            FROM src
            CROSS APPLY OPENJSON(src.Payload, '$.orders')
            WITH (
                Number  nvarchar(50)  '$.number',
                prompts nvarchar(max) '$.prompts' AS JSON
            ) AS o
            CROSS APPLY OPENJSON(o.prompts)
            WITH (
                QuestionCode  nvarchar(50) '$.question.code',
                AnswerLogical bit          '$.answer.logical'
            ) AS p;
            """,
            """
            WITH src AS ( SELECT r.RequestId, r.Created, r.Payload FROM dbo.Requests AS r )
            SELECT src.RequestId, src.Created, o.Number, p.QuestionCode, p.AnswerLogical
            FROM src AS src
            CROSS APPLY OPENJSON(src.Payload, '$.orders')
            WITH ( Number nvarchar(50) '$.number', prompts nvarchar(max) '$.prompts' AS JSON ) AS o
            CROSS APPLY OPENJSON(o.prompts)
            WITH ( QuestionCode nvarchar(50) '$.question.code', AnswerLogical bit '$.answer.logical' ) AS p;
            """);
        Assert.Empty(result.Notes);
        Assert.DoesNotContain(result.Query.AllBlocks(), b => b.IsRaw);
        Assert.Equal(new[] { "src", "o", "p" }, result.Query.Parts[0].Tables.Select(t => t.Alias));
        Assert.Equal("QuestionCode nvarchar(50), AnswerLogical bit", Names(Source(result, "p")));
        Assert.Equal(Source(result, "o"), Assert.Single(Source(result, "p").Call!.Reads));
        Assert.True(Source(result, "p").X > Source(result, "o").X);
    }

    [Fact]
    public async Task The_casts_of_the_openjson_writer()
    {
        var (result, sql) = await Import(
            "SELECT CAST(NULLIF(p.Price, '') AS decimal(18,2)) AS Price FROM dbo.Orders o " +
            "CROSS APPLY OPENJSON(o.Tags) WITH (Price nvarchar(4000) '$.price') AS p");
        Assert.DoesNotContain(result.Query.AllBlocks(), b => b.IsRaw);
        Assert.Contains("NULLIF(p.Price, '')", sql);
        Assert.Contains("AS Price", sql);
    }

    [Fact]
    public Task A_call_in_a_cte_keeps_its_indentation() => AssertRoundTrip(
        "WITH a AS (SELECT j.Code FROM dbo.Orders o CROSS APPLY OPENJSON(o.Tags)\nWITH (\n    Code int '$.c'\n) AS j) SELECT a.Code FROM a",
        "WITH a AS ( SELECT j.Code FROM dbo.Orders AS o CROSS APPLY OPENJSON(o.Tags) WITH ( Code int '$.c' ) AS j ) SELECT a.Code FROM a AS a;");

    [Fact]
    public async Task Openjson_without_with()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id, j.[key], j.value FROM dbo.Orders o CROSS APPLY OPENJSON(CASE WHEN ISJSON(o.Tags) = 1 THEN o.Tags END) j",
            "SELECT o.Id, j.[key], j.value FROM dbo.Orders AS o CROSS APPLY OPENJSON(CASE WHEN ISJSON(o.Tags) = 1 THEN o.Tags END) AS j;");
        Assert.Equal(new[] { "key", "value", "type" }, Source(result, "j").Columns.Select(c => c.Name));
    }

    [Theory]
    [InlineData("STRING_SPLIT(o.Tags, ',')", "value")]
    [InlineData("STRING_SPLIT(o.Tags, ',', 1)", "value,ordinal")]
    [InlineData("STRING_SPLIT(o.Tags, ',', 0)", "value")]
    public async Task String_split_with_ordinal(string call, string columns)
    {
        var result = await AssertRoundTrip(
            $"SELECT o.Id, x.value FROM dbo.Orders o OUTER APPLY {call} x",
            $"SELECT o.Id, x.value FROM dbo.Orders AS o OUTER APPLY {call} AS x;");
        Assert.Equal(columns, string.Join(",", Source(result, "x").Columns.Select(c => c.Name)));
        Assert.Equal(ApplyKind.Outer, Source(result, "x").Apply);
    }

    [Fact]
    public async Task Values_with_column_names()
    {
        var result = await AssertRoundTrip(
            "SELECT v.Kind, v.Amount FROM dbo.Orders o CROSS APPLY (VALUES ('Id', o.Id), ('Total', o.Total)) v (Kind, Amount)",
            "SELECT v.Kind, v.Amount FROM dbo.Orders AS o CROSS APPLY (VALUES ('Id', o.Id), ('Total', o.Total)) AS v (Kind, Amount);");
        Assert.Equal("Kind, Amount", Names(Source(result, "v")));
    }

    [Fact]
    public async Task Table_function_uses_the_catalog()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id, f.* FROM dbo.Orders o CROSS APPLY dbo.LinesOf(o.Id) f",
            "SELECT o.Id, f.LineId, f.Price FROM dbo.Orders AS o CROSS APPLY dbo.LinesOf(o.Id) AS f;");
        Assert.Empty(result.Notes);
        Assert.Equal("LineId int, Price money", Names(Source(result, "f")));
    }

    [Fact]
    public async Task Table_function_unknown_uses_the_columns_of_the_query()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id, f.Code FROM dbo.Orders o CROSS APPLY dbo.Unknown(o.Id) f WHERE f.Active = 1",
            "SELECT o.Id, f.Code FROM dbo.Orders AS o CROSS APPLY dbo.Unknown(o.Id) AS f WHERE f.Active = 1;");
        Assert.Equal("Code, Active", Names(Source(result, "f")));
        Assert.Contains("dbo.Unknown", Assert.Single(result.Notes));
    }

    [Fact]
    public async Task A_date_part_is_not_a_column()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id FROM dbo.Orders o CROSS APPLY dbo.LinesOf(DATEDIFF(day, '20260101', CustomerId)) f",
            "SELECT o.Id FROM dbo.Orders AS o CROSS APPLY dbo.LinesOf(DATEDIFF(day, '20260101', o.CustomerId)) AS f;");
        Assert.Single(Source(result, "f").Call!.Parts, p => p.Column != null);
    }

    [Fact]
    public async Task Rename_changes_the_imported_call()
    {
        var (result, _) = await Import("SELECT x.value FROM dbo.Orders o CROSS APPLY STRING_SPLIT(o.Tags, ',') x");
        var block = result.Query.Parts[0];
        block.RenameAlias(block.Tables[0], "ord");
        Assert.Contains("FROM dbo.Orders AS ord CROSS APPLY STRING_SPLIT(ord.Tags, ',') AS x", Flat(SqlGenerator.Generate(result.Query)));
    }

    // ───────────────────────────── subselects ─────────────────────────────

    [Fact]
    public async Task Outer_apply_top_1()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id, l.Price FROM dbo.Orders o " +
            "OUTER APPLY (SELECT TOP 1 l.Price FROM dbo.Lines l WHERE l.OrderId = o.Id ORDER BY l.Price DESC) l",
            """
            SELECT o.Id, l.Price FROM dbo.Orders AS o
            OUTER APPLY ( SELECT TOP 1 l.Price FROM dbo.Lines l WHERE l.OrderId = o.Id ORDER BY l.Price DESC ) AS l;
            """);
        Assert.False(result.Query.Parts[0].IsRaw);
        Assert.True(Source(result, "l").Block!.IsRaw);
        Assert.Equal(SourceKind.Subquery, Source(result, "l").Kind);
    }

    [Fact]
    public async Task Correlated_filter_stays_a_condition()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id, l.Price, l.Total FROM dbo.Orders o CROSS APPLY (SELECT l.Price, o.Total FROM dbo.Lines l WHERE l.OrderId = o.Id) l",
            """
            SELECT o.Id, l.Price, l.Total FROM dbo.Orders AS o
            CROSS APPLY ( SELECT l.Price, o.Total AS Total FROM dbo.Lines AS l WHERE l.OrderId = o.Id ) AS l;
            """);
        var sub = Source(result, "l").Block!;
        Assert.False(sub.IsRaw);
        Assert.Equal("=o.Id", Assert.IsType<ColumnCondition>(Assert.Single(sub.Filters)).Value); // the same as in EXISTS today
    }

    [Fact]
    public async Task Unqualified_outer_column_keeps_the_subselect_as_written()
    {
        const string sub = "SELECT l.Id FROM dbo.Lines l WHERE l.OrderId = CustomerId";
        var result = await AssertRoundTrip(
            $"SELECT o.Id, x.Id FROM dbo.Orders o CROSS APPLY ({sub}) x",
            $"SELECT o.Id AS Id_o, x.Id AS Id_x FROM dbo.Orders AS o CROSS APPLY ( {sub} ) AS x;");
        Assert.True(Source(result, "x").Block!.IsRaw);
        Assert.False(result.Query.Parts[0].IsRaw);
    }

    [Fact]
    public async Task Unqualified_inner_columns_stay_visual()
    {
        var (result, _) = await Import("SELECT x.Price FROM dbo.Orders o CROSS APPLY (SELECT Price FROM dbo.Lines WHERE OrderId = o.Id) x");
        Assert.False(Source(result, "x").Block!.IsRaw);
    }

    [Fact]
    public async Task Rebuild_of_a_subselect_also_checks_the_outer_columns()
    {
        var (result, _) = await Import("SELECT x.Id FROM dbo.Orders o CROSS APPLY (SELECT l.Id FROM dbo.Lines l WHERE l.OrderId = CustomerId) x");
        var block = Source(result, "x").Block!;
        await SqlImport.RebuildAsync(result.Query, block, "Shop", Columns);
        Assert.True(block.IsRaw);
        block.RawSql = "SELECT l.Id FROM dbo.Lines l WHERE l.OrderId = o.CustomerId";
        await SqlImport.RebuildAsync(result.Query, block, "Shop", Columns);
        Assert.False(block.IsRaw);
    }

    // ───────────────────────────── the sequence ─────────────────────────────

    [Theory]
    [InlineData("dbo.Orders AS o FULL JOIN dbo.Customers AS c ON c.Id = o.CustomerId CROSS APPLY dbo.LinesOf(o.Id) AS f LEFT JOIN " +
        "dbo.Lines AS l ON l.OrderId = o.Id")]
    [InlineData("dbo.Orders AS o CROSS APPLY dbo.LinesOf(o.Id) AS f FULL JOIN dbo.Customers AS c ON c.Id = o.CustomerId")]
    [InlineData("dbo.Orders AS o CROSS APPLY dbo.LinesOf(o.Id) AS f RIGHT JOIN dbo.Lines AS l ON l.Id = f.LineId")]
    [InlineData("dbo.Orders AS o CROSS JOIN dbo.Customers AS c CROSS APPLY dbo.LinesOf(c.Id) AS f FULL JOIN dbo.Lines AS l ON " +
        "l.OrderId = o.Id AND l.Id = f.LineId")]
    [InlineData("dbo.Orders AS o CROSS JOIN dbo.Customers AS c CROSS APPLY dbo.LinesOf(o.Id) AS f FULL JOIN dbo.Lines AS l ON l.OrderId = o.Id")]
    public Task Full_join_order_survives_the_round_trip(string from) =>
        AssertRoundTrip($"SELECT o.Id FROM {from}", $"SELECT o.Id FROM {from};");

    // ───────────────────────────── kept as written ─────────────────────────────

    [Theory]
    [InlineData("SELECT r.* FROM dbo.Orders o CROSS APPLY dbo.Unknown(o.Id) r")]
    [InlineData("SELECT o.Id, r.* FROM dbo.Orders o CROSS APPLY dbo.Unknown(o.Id) r")]
    public async Task Star_over_unknown_columns_is_kept_as_written(string sql)
    {
        var result = await AssertRoundTrip(sql, sql + ";");
        Assert.True(result.Query.Parts[0].IsRaw);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Orders o CROSS APPLY o.Tags.nodes('/a') AS t (c)")]
    [InlineData("SELECT o.Id FROM dbo.Orders o CROSS APPLY dbo.Customers c")]
    [InlineData("SELECT o.Id FROM dbo.Orders o CROSS APPLY dbo.LinesOf((SELECT MAX(Id) FROM dbo.Customers)) f")]
    [InlineData("SELECT o.Id FROM dbo.Orders o CROSS APPLY dbo.LinesOf(z.Id) f")]
    [InlineData("SELECT value FROM dbo.Orders o CROSS APPLY STRING_SPLIT(o.Tags, ',')")]
    public async Task Unsupported_apply_is_kept_as_written(string sql)
    {
        var result = await AssertRoundTrip(sql, sql + ";");
        Assert.True(result.Query.Parts[0].IsRaw);
        Assert.NotEmpty(result.Notes);
    }

    // ───────────────────────────── found by the review: the meaning must not change ─────────────────────────────

    [Theory]
    [InlineData("WITH a AS (SELECT * FROM dbo.Orders o CROSS APPLY dbo.Unknown(o.Id) f) SELECT a.* FROM a",
        "WITH a AS ( SELECT * FROM dbo.Orders AS o CROSS APPLY dbo.Unknown(o.Id) AS f ) SELECT a.* FROM a;")]
    [InlineData("WITH a AS (SELECT * FROM #work w) SELECT a.* FROM a", "WITH a AS ( SELECT * FROM [#work] AS w ) SELECT a.* FROM a;")]
    [InlineData("SELECT x.* FROM dbo.Orders o CROSS APPLY (SELECT * FROM dbo.Nope t WHERE t.Id = o.Id) x",
        "SELECT x.* FROM dbo.Orders o CROSS APPLY (SELECT * FROM dbo.Nope t WHERE t.Id = o.Id) x;")]
    public async Task Star_through_a_block_with_unknown_columns_is_kept_as_written(string sql, string expected)
    {
        var result = await AssertRoundTrip(sql, expected);
        Assert.True(result.Query.Parts[0].IsRaw);
    }

    [Fact]
    public async Task Star_through_a_block_with_known_columns_stays_visual()
    {
        var (result, _) = await Import("WITH a AS (SELECT * FROM dbo.Orders o CROSS APPLY dbo.LinesOf(o.Id) f) SELECT a.* FROM a");
        Assert.Equal(6, result.Query.Parts[0].Outputs.Count);
    }

    [Theory]
    [InlineData("RIGHT")]
    [InlineData("FULL")]
    public async Task A_right_or_full_join_after_a_comma_is_kept_as_written(string kind)
    {
        var sql = $"SELECT o.Id FROM dbo.Orders o, dbo.Customers c {kind} JOIN dbo.Lines l ON l.Id = c.Id CROSS APPLY dbo.LinesOf(l.Id) f";
        var result = await AssertRoundTrip(sql, sql + ";");
        Assert.True(result.Query.Parts[0].IsRaw);
    }

    [Fact]
    public Task Other_joins_after_a_comma_stay_visual() => AssertRoundTrip(
        "SELECT o.Id FROM dbo.Orders o, dbo.Customers c LEFT JOIN dbo.Lines l ON l.Id = c.Id CROSS APPLY dbo.LinesOf(l.Id) f",
        "SELECT o.Id FROM dbo.Orders AS o CROSS JOIN dbo.Customers AS c LEFT JOIN dbo.Lines AS l ON l.Id = c.Id " +
        "CROSS APPLY dbo.LinesOf(l.Id) AS f;");

    [Fact]
    public async Task An_opened_query_runs_in_its_own_database()
    {
        var result = await AssertRoundTrip(
            "SELECT t.Id, f.LineId FROM Other.dbo.Orders t CROSS APPLY dbo.LinesOf(t.Id) f",
            "SELECT t.Id, f.LineId FROM Other.dbo.Orders AS t CROSS APPLY dbo.LinesOf(t.Id) AS f;");
        Assert.Equal("Shop", result.Query.Database);
    }

    [Fact]
    public Task A_column_of_the_call_in_exists_does_not_go_to_the_inner_table() => AssertRoundTrip(
        "SELECT o.Id FROM dbo.Orders o CROSS APPLY STRING_SPLIT(o.Tags, ',') x WHERE EXISTS (SELECT c.Id FROM dbo.Customers c WHERE c.Name = value)",
        "SELECT o.Id FROM dbo.Orders AS o CROSS APPLY STRING_SPLIT(o.Tags, ',') AS x " +
        "WHERE EXISTS ( SELECT c.Id FROM dbo.Customers AS c WHERE c.Name = value );");

    [Fact]
    public async Task A_subselect_on_an_unreadable_table_beside_an_apply_is_kept_as_written()
    {
        const string sub = "SELECT n.Id FROM dbo.Nope n WHERE n.Name = value";
        await AssertRoundTrip(
            $"SELECT o.Id FROM dbo.Orders o CROSS APPLY STRING_SPLIT(o.Tags, ',') x WHERE EXISTS ({sub})",
            $"SELECT o.Id FROM dbo.Orders AS o CROSS APPLY STRING_SPLIT(o.Tags, ',') AS x WHERE EXISTS ( {sub} );");
    }

    [Fact]
    public Task A_column_without_a_known_source_keeps_its_name() => AssertRoundTrip(
        "WITH a AS (SELECT o.Id, Code FROM dbo.Orders o CROSS APPLY dbo.Unknown(o.Id) f) SELECT a.Code FROM a",
        "WITH a AS ( SELECT o.Id, Code AS Code FROM dbo.Orders AS o CROSS APPLY dbo.Unknown(o.Id) AS f ) SELECT a.Code FROM a AS a;");

    // ───────────────────────────── CTE column lists ─────────────────────────────

    [Fact]
    public async Task Cte_column_list_survives()
    {
        var result = await AssertRoundTrip(
            "WITH src (A, B) AS (SELECT Id, Total FROM dbo.Orders) SELECT src.A FROM src",
            "WITH src (A, B) AS ( SELECT Id, Total FROM dbo.Orders ) SELECT src.A FROM src AS src;");
        Assert.Equal(new[] { "A", "B" }, Source(result, "src").Columns.Select(c => c.Name));
    }

    [Fact]
    public async Task Rebuild_turns_the_column_list_into_names()
    {
        var (result, _) = await Import("WITH src (A, B) AS (SELECT Id, Total FROM dbo.Orders) SELECT src.A FROM src");
        var cte = result.Query.Ctes[0];
        await SqlImport.RebuildAsync(result.Query, cte, "Shop", Columns);
        Assert.False(cte.IsRaw);
        Assert.StartsWith("WITH src AS ( SELECT Orders.Id AS A, Orders.Total AS B FROM dbo.Orders AS Orders )",
            Flat(SqlGenerator.Generate(result.Query)));
    }

    [Fact]
    public async Task A_date_part_is_not_a_column_of_an_unreadable_table()
    {
        var (result, _) = await Import("SELECT DATEADD(day, 1, Due) AS Next FROM #work");
        Assert.Equal("Due", Names(result.Query.Parts[0].Tables[0]));
    }

    // ───────────────────────────── a typed call ─────────────────────────────

    [Fact]
    public async Task A_typed_call_reads_the_sources_of_the_block()
    {
        var (result, _) = await Import("SELECT x.value FROM dbo.Orders o CROSS APPLY STRING_SPLIT(o.Tags, ',') x");
        var block = result.Query.Parts[0];
        var read = SqlImport.ParseCall("STRING_SPLIT(o.Tags, ';', 1)", block, block.Tables[1]);
        Assert.Equal("STRING_SPLIT(o.Tags, ';', 1)", read.Call.Text());
        Assert.Equal(new[] { "value", "ordinal" }, read.Columns!.Select(c => c.Name));
        Assert.Null(read.Function);

        read = SqlImport.ParseCall("dbo.LinesOf(o.Id)", block, null);
        Assert.Null(read.Columns);
        Assert.Equal(new FunctionName(null, "dbo", "LinesOf"), read.Function);

        read = SqlImport.ParseCall("(VALUES (o.Id)) AS v (N)", block, null);
        Assert.Equal("(VALUES (o.Id))", read.Call.Text());
        Assert.Equal(new[] { "N" }, read.Call.AliasColumns);
        Assert.Equal("N", Assert.Single(read.Columns!).Name);
    }

    [Theory]
    [InlineData("STRING_SPLIT(o.Tags, ','")]                     // does not parse
    [InlineData("STRING_SPLIT(x.value, ',')")]                   // reads itself
    [InlineData("STRING_SPLIT(z.Tags, ',')")]                    // no such source
    [InlineData("STRING_SPLIT(o.Tags, ',') AS a WHERE 1 = 1")]   // more than a call
    [InlineData("dbo.Customers")]
    [InlineData("(SELECT 1 AS x)")]
    [InlineData("")]
    public async Task A_typed_call_that_cannot_be_read_gives_a_reason(string text)
    {
        var (result, _) = await Import("SELECT x.value FROM dbo.Orders o CROSS APPLY STRING_SPLIT(o.Tags, ',') x");
        var block = result.Query.Parts[0];
        var error = Assert.Throws<ImportException>(() => SqlImport.ParseCall(text, block, block.Tables[1]));
        Assert.NotEmpty(error.Message);
    }

    /// <summary>The JSON writer gives this SQL for a key that is a list in some items and a plain value in others.</summary>
    [Fact]
    public async Task A_key_that_is_read_two_times_opens_in_visual_query()
    {
        var (result, sql) = await Import("""
            SELECT o.Id, COALESCE(i.Value, i.ValuePlain) AS Value FROM dbo.Orders AS o
            CROSS APPLY OPENJSON(o.Tags) WITH (Value nvarchar(max) '$.value' AS JSON, ValuePlain nvarchar(max) '$.value') AS i;
            """);
        Assert.Empty(result.Notes);
        Assert.DoesNotContain(result.Query.AllBlocks(), b => b.IsRaw);
        Assert.Contains("COALESCE(i.Value, i.ValuePlain) AS Value", sql);
        Assert.Matches(@"Value\s+nvarchar\(max\)\s+'\$\.value' AS JSON,\s+ValuePlain\s+nvarchar\(max\)\s+'\$\.value'", sql);
    }
}
