using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using Xunit;
using static LeanSQL.Tests.ApplySamples;

namespace LeanSQL.Tests;

/// <summary>
/// SQL → builder → SQL. Each case checks the generated SQL (whitespace is ignored). Each case
/// also checks that the round trip is stable: a new import of the generated SQL gives the same SQL.
/// </summary>
public class SqlImportTests
{
    private static readonly Dictionary<string, IReadOnlyList<BuilderColumn>> Catalog = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = new[] { Col("Id", "int", true), Col("CustomerId", "int"), Col("Total", "decimal(18,2)"), Col("Created", "datetime2"), Col("Tags", "nvarchar(200)") },
        ["dbo.Customers"] = new[] { Col("Id", "int", true), Col("Name", "nvarchar(50)"), Col("Active", "bit") }
    };

    private static readonly ImportCheck Check = new(Catalog);

    private static Task<IReadOnlyList<BuilderColumn>?> Columns(string database, string schema, string table) =>
        Check.Columns(database, schema, table);

    private static Task<(ImportResult Result, string Sql)> Import(string sql) => Check.Import(sql);

    private static Task<ImportResult> AssertRoundTrip(string sql, string expected) => Check.RoundTrip(sql, expected);

    [Fact]
    public Task Columns_and_a_filter() => AssertRoundTrip(
        "SELECT r.Id, r.Customerid FROM dbo.Orders AS r WHERE r.Id > 5",
        "SELECT r.Id, r.CustomerId FROM dbo.Orders AS r WHERE r.Id > 5;");

    [Fact]
    public async Task Joins_keep_their_kind_conditions_and_table_hints()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id, c.Name FROM dbo.Orders o WITH (NOLOCK) LEFT JOIN dbo.Customers c ON c.Id = o.CustomerId AND c.Active = 1",
            "SELECT o.Id, c.Name FROM dbo.Orders AS o WITH (NOLOCK) LEFT JOIN dbo.Customers AS c ON c.Id = o.CustomerId AND c.Active = 1;");
        var join = Assert.Single(result.Query.Parts[0].Joins);
        Assert.Equal(JoinKind.Left, join.Kind);
        Assert.Equal("o", join.First.Alias);
        Assert.Equal(2, join.Conditions.Count);
    }

    [Fact]
    public async Task Aggregates_group_by_having_and_order_by()
    {
        var result = await AssertRoundTrip(
            """
            SELECT c.Name, COUNT(*) AS Orders, SUM(o.Total) AS Revenue
            FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.CustomerId
            GROUP BY c.Name
            HAVING COUNT(o.Id) > 10
            ORDER BY Revenue DESC
            """,
            """
            SELECT c.Name, COUNT(*) AS Orders, SUM(o.Total) AS Revenue
            FROM dbo.Orders AS o INNER JOIN dbo.Customers AS c ON c.Id = o.CustomerId
            GROUP BY c.Name
            HAVING COUNT(o.Id) > 10
            ORDER BY Revenue DESC;
            """);
        var part = result.Query.Parts[0];
        Assert.True(part.IsGrouped);
        Assert.Equal(Aggregate.Sum, part.Outputs[2].Agg);
        Assert.NotNull(Assert.Single(result.Query.OrderBy).Output);
    }

    [Fact]
    public async Task Cte_union_and_case()
    {
        var result = await AssertRoundTrip(
            """
            WITH Active AS (SELECT o.Id, o.Total FROM dbo.Orders o WHERE o.Total > 0)
            SELECT a.Id, CASE WHEN a.Total >= 100 THEN 'Big' ELSE 'Small' END AS Size FROM Active a
            UNION ALL
            SELECT h.Id, 'History' FROM dbo.Orders h
            """,
            """
            WITH Active AS ( SELECT o.Id, o.Total FROM dbo.Orders AS o WHERE o.Total > 0 )
            SELECT a.Id, CASE WHEN a.Total >= 100 THEN 'Big' ELSE 'Small' END AS Size FROM Active AS a
            UNION ALL
            SELECT h.Id, 'History' AS Expr2 FROM dbo.Orders AS h;
            """);
        var query = result.Query;
        Assert.Single(query.Ctes);
        Assert.Equal(2, query.Parts.Count);
        Assert.Equal(SetOperator.UnionAll, query.SetOps[0]);
        Assert.Equal(SourceKind.Cte, query.Parts[0].Tables[0].Kind);
        Assert.NotNull(query.Parts[0].Outputs[1].Case);
    }

    [Fact]
    public async Task In_subselect_becomes_a_subselect_block()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id FROM dbo.Orders o WHERE o.CustomerId IN (SELECT c.Id FROM dbo.Customers c WHERE c.Active = 1)",
            "SELECT o.Id FROM dbo.Orders AS o WHERE o.CustomerId IN ( SELECT c.Id FROM dbo.Customers AS c WHERE c.Active = 1 );");
        var filter = Assert.IsType<SubqueryCondition>(Assert.Single(result.Query.Parts[0].Filters));
        Assert.Equal(CompareOp.InSubquery, filter.Op);
    }

    [Fact]
    public async Task Derived_table_becomes_a_subselect_source()
    {
        var result = await AssertRoundTrip(
            "SELECT t.CustomerId FROM (SELECT o.CustomerId FROM dbo.Orders o WHERE o.Total > 10) AS t",
            "SELECT t.CustomerId FROM ( SELECT o.CustomerId FROM dbo.Orders AS o WHERE o.Total > 10 ) AS t;");
        Assert.Equal(SourceKind.Subquery, result.Query.Parts[0].Tables[0].Kind);
    }

    [Fact]
    public async Task Conditions_the_pickers_cant_show_are_kept_as_written()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id FROM dbo.Orders o WHERE (o.Total > 10 OR o.Total < 1) AND YEAR(o.Created) = 2025 AND o.CustomerId = 3",
            "SELECT o.Id FROM dbo.Orders AS o WHERE (o.Total > 10 OR o.Total < 1) AND YEAR(o.Created) = 2025 AND o.CustomerId = 3;");
        var filters = result.Query.Parts[0].Filters;
        Assert.Equal(3, filters.Count);
        Assert.IsType<SqlCondition>(filters[0]);
        Assert.IsType<SqlCondition>(filters[1]);
        Assert.IsType<ColumnCondition>(filters[2]);
    }

    [Theory]
    [InlineData("dbo.Orders AS o CROSS JOIN dbo.Customers AS c LEFT JOIN dbo.Orders AS p ON p.Id = o.Id")]
    [InlineData("dbo.Orders AS o CROSS JOIN dbo.Customers AS c INNER JOIN dbo.Orders AS p ON p.Id = o.Id")]
    [InlineData("dbo.Orders AS o CROSS JOIN dbo.Customers AS c FULL JOIN dbo.Orders AS p ON p.Id = o.Id")]
    [InlineData("dbo.Orders AS o CROSS JOIN dbo.Customers AS c RIGHT JOIN dbo.Orders AS p ON p.Id = o.Id")]
    [InlineData("dbo.Orders AS o FULL JOIN dbo.Orders AS p ON p.Id = o.Id CROSS JOIN dbo.Customers AS c")]
    [InlineData("dbo.Orders AS o CROSS JOIN dbo.Customers AS c LEFT JOIN dbo.Orders AS p ON p.Id = o.Id FULL JOIN dbo.Orders AS q ON q.Id = p.Id")]
    public Task Joins_keep_the_written_order(string from) =>
        AssertRoundTrip($"SELECT o.Id FROM {from}", $"SELECT o.Id FROM {from};");

    [Theory]
    [InlineData("SELECT o.Id FROM dbo.Orders o WHERE 1=1")]
    [InlineData("SELECT o.Id FROM dbo.Orders o WHERE o.Id > 5 AND 1=1")]
    [InlineData("SELECT o.CustomerId, COUNT(*) AS n FROM dbo.Orders o GROUP BY o.CustomerId HAVING 1=1")]
    public async Task Sql_conditions_in_where_and_having_are_not_in_the_summary(string sql)
    {
        var (result, generated) = await Import(sql);
        Assert.Empty(result.Notes);
        Assert.Contains("1=1", generated);
    }

    [Fact]
    public async Task A_sql_condition_in_a_join_is_in_the_summary()
    {
        var (result, _) = await Import("SELECT o.Id FROM dbo.Orders o INNER JOIN dbo.Customers c ON c.Id = o.CustomerId AND 1=1");
        Assert.Contains("ON of c", Assert.Single(result.Notes));
    }

    [Fact]
    public async Task Distinct_top_and_order_by()
    {
        var result = await AssertRoundTrip(
            "SELECT DISTINCT TOP (5) o.CustomerId FROM dbo.Orders o ORDER BY o.CustomerId",
            "SELECT DISTINCT TOP (5) o.CustomerId FROM dbo.Orders AS o ORDER BY CustomerId;");
        Assert.True(result.Query.Parts[0].Distinct);
        Assert.Equal("5", result.Query.Parts[0].TopValue);
    }

    [Fact]
    public async Task Offset_and_option_are_kept_after_order_by()
    {
        var result = await AssertRoundTrip(
            "SELECT o.Id FROM dbo.Orders o ORDER BY o.Id OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY OPTION (RECOMPILE)",
            "SELECT o.Id FROM dbo.Orders AS o ORDER BY Id OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY OPTION (RECOMPILE);");
        Assert.Contains("OPTION (RECOMPILE)", result.Query.Suffix);
    }

    [Fact]
    public Task Group_by_without_aggregates_is_distinct() => AssertRoundTrip(
        "SELECT o.CustomerId FROM dbo.Orders o GROUP BY o.CustomerId",
        "SELECT DISTINCT o.CustomerId FROM dbo.Orders AS o;");

    /// <summary>A column goes into the GROUP BY only if it has a column of a source outside an aggregate, a window function and a subselect.</summary>
    [Theory]
    [InlineData("100.0 * SUM(o.Total) / COUNT(*) AS Average", "")]
    [InlineData("COUNT(*) AS N, 100.0 * SUM(o.Total) / COUNT(*) AS Average", "")]
    [InlineData("COUNT(*) AS N, SUM(o.Total) / 100 AS Hundreds", "")]
    [InlineData("COUNT(*) AS N, 100 * o.Total AS Cents", ", 100 * o.Total")]
    [InlineData("COUNT(*) AS N, 'Total: ' + o.Tags AS Text", ", 'Total: ' + o.Tags")]
    [InlineData("COUNT(*) AS N, -o.Total AS Minus", ", -o.Total")]
    [InlineData("COUNT(*) AS N, 'Order' AS Kind, 2 * 3 AS Six, NULL AS Nothing", "")]
    [InlineData("COUNT(*) AS N, DATEPART(year, GETDATE()) AS ThisYear", "")]
    [InlineData("COUNT(*) AS N, 1.0 * SUM(SUM(o.Total)) OVER () AS AllOrders", "")]
    [InlineData("COUNT(*) AS N, (SELECT MAX(c.Id) FROM dbo.Customers AS c) AS Last", "")]
    public async Task Group_by_has_the_columns_that_need_it(string columns, string keys)
    {
        var sql = $"SELECT o.CustomerId, {columns} FROM dbo.Orders AS o GROUP BY o.CustomerId{keys}";
        ImportCheck.Valid(sql);
        Assert.False((await AssertRoundTrip(sql, sql + ";")).Query.Parts[0].IsRaw);
    }

    /// <summary>With DISTINCT in place of the GROUP BY, SQL Server refuses these queries, or they return more rows.</summary>
    [Theory]
    [InlineData("SELECT o.CustomerId FROM dbo.Orders AS o GROUP BY o.CustomerId", "ORDER BY COUNT(*) DESC")]
    [InlineData("SELECT o.CustomerId FROM dbo.Orders AS o GROUP BY o.CustomerId", "ORDER BY o.CustomerId % 10")]
    [InlineData("SELECT o.CustomerId, ROW_NUMBER() OVER (ORDER BY o.CustomerId) AS R FROM dbo.Orders AS o GROUP BY o.CustomerId", "")]
    [InlineData("SELECT o.CustomerId, NEWID() AS Id FROM dbo.Orders AS o GROUP BY o.CustomerId", "")]
    public async Task A_group_by_that_is_not_the_same_as_distinct_is_kept(string select, string orderBy)
    {
        var result = await AssertRoundTrip($"{select} {orderBy}", $"{select} {orderBy}".Trim() + ";");
        Assert.Equal(select, result.Query.Parts[0].RawSql);
    }

    [Fact]
    public Task Group_by_without_aggregates_is_distinct_also_with_a_sort_and_a_constant() => AssertRoundTrip(
        "SELECT o.CustomerId, 'Order' AS Kind FROM dbo.Orders o GROUP BY o.CustomerId ORDER BY o.CustomerId",
        "SELECT DISTINCT o.CustomerId, 'Order' AS Kind FROM dbo.Orders AS o ORDER BY CustomerId;");

    [Fact]
    public async Task Unknown_tables_get_the_columns_the_query_uses()
    {
        var result = await AssertRoundTrip(
            "SELECT t.A, t.B FROM #work t",
            "SELECT t.A, t.B FROM [#work] AS t;");
        Assert.Equal(new[] { "A", "B" }, result.Query.Parts[0].Tables[0].Columns.Select(c => c.Name));
    }

    [Fact]
    public async Task Only_select_statements_open()
    {
        await Assert.ThrowsAsync<ImportException>(() => SqlImport.ImportAsync("UPDATE dbo.Orders SET Total = 0", "Shop", Columns));
        await Assert.ThrowsAsync<ImportException>(() => SqlImport.ImportAsync("SELECT FROM WHERE", "Shop", Columns));
    }

    [Fact]
    public async Task Tables_are_arranged_by_joins_and_the_layout_line_puts_them_back()
    {
        var (first, _) = await Import("SELECT o.Id, c.Name FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.CustomerId");
        var tables = first.Query.Parts[0].Tables;
        Assert.True(tables[1].X > tables[0].X); // the joined table is in the next column

        tables[1].X = 700;
        tables[1].Y = 500;
        tables[1].Compact = true;
        var signed = SqlGenerator.Generate(first.Query, signed: true, layout: true);
        Assert.StartsWith(CanvasLayout.Signature + "\n-- LeanSQL layout: ", signed);

        var again = await SqlImport.ImportAsync(signed, "Shop", Columns);
        var c = again.Query.Parts[0].Tables[1];
        Assert.Equal((700.0, 500.0, true), (c.X, c.Y, c.Compact));
    }

    [Fact]
    public void Statement_at_the_cursor_keeps_the_layout_line_above_it()
    {
        const string script = "SELECT 1;\nGO\n/*Created with LeanSQL*/\n-- LeanSQL layout: {}\nSELECT o.Id FROM dbo.Orders o;";
        var statement = SqlImport.QueryAt(script, script.IndexOf("o.Id", StringComparison.Ordinal), 0).Sql;
        Assert.StartsWith("/*Created with LeanSQL*/", statement);
        Assert.Contains("-- LeanSQL layout:", statement);
    }

    [Fact]
    public void Statement_at_the_cursor()
    {
        const string script = "SELECT 1;\nSELECT o.Id FROM dbo.Orders o;\nGO\nSELECT 2;";
        var caret = script.IndexOf("o.Id", StringComparison.Ordinal);
        Assert.StartsWith("SELECT o.Id", SqlImport.QueryAt(script, caret, 0).Sql);
    }

    // ───────────────────────────── the target of a sort ─────────────────────────────

    private const string DayText = "CONVERT(nvarchar(10), o.Created, 104)";

    [Theory]
    [InlineData("SELECT TOP (10) o.Id, " + DayText + " AS Day", "o.Created DESC", "o.Created DESC")]
    [InlineData("SELECT TOP (10) o.Id, " + DayText + " AS Created", "o.Created DESC", "o.Created DESC")]
    [InlineData("SELECT o.Id, " + DayText + " AS Day, o.Created", "o.Created", "Created")] // the plain column is also in the result
    [InlineData("SELECT o.Id, " + DayText + " AS Day", "Created", "o.Created")]
    public Task A_sort_by_a_column_does_not_become_a_sort_by_its_formatted_text(string select, string sort, string expected) =>
        AssertRoundTrip($"{select} FROM dbo.Orders AS o ORDER BY {sort}", $"{select} FROM dbo.Orders AS o ORDER BY {expected};");

    [Theory]
    [InlineData("Created", "Created")]
    [InlineData("2", "Created")]
    public async Task A_sort_by_a_formatted_output_stays_a_sort_by_the_output(string sort, string expected)
    {
        const string select = "SELECT o.Id, " + DayText + " AS Created FROM dbo.Orders AS o";
        var result = await AssertRoundTrip($"{select} ORDER BY {sort}", $"{select} ORDER BY {expected};");
        Assert.Same(result.Query.Parts[0].Outputs[1], Assert.Single(result.Query.OrderBy).Output);
    }

    [Fact]
    public async Task A_formatted_column_without_a_name_is_not_the_target_of_a_sort()
    {
        var (result, sql) = await Import($"SELECT o.Id, {DayText} FROM dbo.Orders AS o ORDER BY Created");
        Assert.Null(Assert.Single(result.Query.OrderBy).Output);
        Assert.EndsWith("ORDER BY o.Created;", ImportCheck.Flat(sql));
    }

    [Theory]
    [InlineData("SELECT DISTINCT " + DayText + " AS Day FROM dbo.Orders AS o", "o.Created")] // not a valid query, but the meaning must not change
    [InlineData("SELECT c.Name FROM dbo.Customers AS c", "Name COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT c.Name AS N FROM dbo.Customers AS c", "c.Name COLLATE Latin1_General_BIN2")]
    public async Task A_sort_that_the_list_cannot_show_stays_as_written(string select, string sort)
    {
        var result = await AssertRoundTrip($"{select} ORDER BY {sort}", $"{select} ORDER BY {sort};");
        Assert.Equal(sort, Assert.Single(result.Query.OrderBy).Raw);
    }

    // ───────────────────────────── values with COLLATE ─────────────────────────────

    [Theory]
    [InlineData("c.Name = @name COLLATE Latin1_General_CI_AI")]
    [InlineData("c.Name = N'Ann' COLLATE Latin1_General_CI_AI")]
    [InlineData("c.Name <> @name COLLATE Latin1_General_CI_AI")]
    [InlineData("c.Name NOT LIKE @name COLLATE Latin1_General_CI_AI")]
    [InlineData("c.Name LIKE N'A%' COLLATE Latin1_General_CI_AI")]
    [InlineData("c.Name IN (@name COLLATE Latin1_General_CI_AI, N'a, b' COLLATE Latin1_General_CI_AI, N'c', @name)")]
    [InlineData("c.Name BETWEEN @name COLLATE Latin1_General_CI_AI AND N'Z' COLLATE Latin1_General_CI_AI")]
    public Task A_value_keeps_its_collate(string condition)
    {
        var sql = $"DECLARE @name nvarchar(50) = N'Ann'; SELECT c.Id FROM dbo.Customers AS c WHERE {condition};";
        return AssertRoundTrip(sql, sql);
    }

    [Theory]
    [InlineData("CASE WHEN c.Active = 1 THEN @name COLLATE Latin1_General_CI_AI ELSE N'x' COLLATE Latin1_General_CI_AI END")]
    [InlineData("COALESCE(c.Name, @name COLLATE Latin1_General_CI_AI)")]
    public Task A_result_value_keeps_its_collate(string expression)
    {
        var sql = $"DECLARE @name nvarchar(50) = N'Ann'; SELECT {expression} AS X FROM dbo.Customers AS c;";
        return AssertRoundTrip(sql, sql);
    }

    // ───────────────────────────── USE above the query ─────────────────────────────

    [Theory]
    [InlineData("USE ShopB;\nGO\nSELECT o.Id FROM dbo.Orders o;", "ShopB")]
    [InlineData("SELECT o.Id FROM dbo.Orders o;", "Shop")]
    public async Task The_query_opens_in_the_database_of_the_use(string script, string expected)
    {
        var databases = new List<string>();
        var result = await SqlImport.ImportAsync(SqlImport.QueryAt(script, script.Length, 0), "Shop", (database, schema, table) =>
        {
            databases.Add(database);
            return Columns(database, schema, table);
        });
        Assert.Equal(expected, result.Query.Database);
        Assert.Equal(expected, Assert.Single(databases));
        Assert.Empty(result.LeftOut);
        Assert.Contains("FROM dbo.Orders AS o", ImportCheck.Flat(SqlGenerator.Generate(result.Query))); // no database before the table
    }

    [Theory]
    [InlineData("(SELECT CustomerId, Id FROM dbo.Orders) AS s PIVOT (COUNT(Id) FOR CustomerId IN ([1], [2])) AS p", "it uses PIVOT or UNPIVOT")]
    [InlineData("dbo.Orders UNPIVOT (Value FOR Name IN (Id, CustomerId)) AS u", "it uses PIVOT or UNPIVOT")]
    [InlineData("dbo.Customers AS c JOIN dbo.Orders PIVOT (COUNT(Id) FOR CustomerId IN ([1])) AS p ON p.[1] = c.Id", "it uses PIVOT or UNPIVOT")]
    [InlineData("dbo.Orders AS a LEFT JOIN dbo.Orders AS o JOIN dbo.Customers AS c ON c.Id = o.CustomerId ON o.Id = a.Id", "it has a join inside a join")]
    [InlineData("dbo.LinesOf(1) AS f", "it reads from a table function, OPENJSON, VALUES or a table variable")]
    public async Task A_select_that_is_kept_as_written_tells_why(string from, string reason)
    {
        var query = await Check.Open($"SELECT * FROM {from}");
        Assert.True(query.Parts[0].IsRaw);
        Assert.Equal(reason, query.Parts[0].RawReason);
    }
}
