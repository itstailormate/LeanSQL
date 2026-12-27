using LeanSQL.Builder;
using Xunit;
using static LeanSQL.Tests.ApplySamples;
using static LeanSQL.Tests.ImportCheck;

namespace LeanSQL.Tests;

/// <summary>Formatting steps: the SQL that they write, and how the import maps SQL back into them.</summary>
public class FormattingTests
{
    [Fact]
    public void Each_time_step_writes_its_own_sql() =>
        Assert.Equal(Formatting.Units.Count, Formatting.Units.Select(u => Formatting.Time(u.Unit, "x")).Distinct().Count());

    [Theory]
    [InlineData(TimeUnit.Year, "DATEPART(YEAR, x)")]
    [InlineData(TimeUnit.Week, "DATEPART(ISO_WEEK, x)")]
    [InlineData(TimeUnit.Quarter, "DATEPART(QUARTER, x)")]
    [InlineData(TimeUnit.SoDay, "CAST(x AS date)")]
    [InlineData(TimeUnit.SoWeek, "DATEADD(DAY, -(DATEDIFF(DAY, 0, x) % 7), CAST(x AS date))")]
    [InlineData(TimeUnit.EoWeek, "DATEADD(DAY, 6 - DATEDIFF(DAY, 0, x) % 7, CAST(x AS date))")]
    [InlineData(TimeUnit.SoMonth, "DATEFROMPARTS(YEAR(x), MONTH(x), 1)")]
    [InlineData(TimeUnit.EoMonth, "EOMONTH(x)")]
    [InlineData(TimeUnit.SoQuarter, "DATEFROMPARTS(YEAR(x), DATEPART(QUARTER, x) * 3 - 2, 1)")]
    [InlineData(TimeUnit.EoQuarter, "EOMONTH(DATEFROMPARTS(YEAR(x), DATEPART(QUARTER, x) * 3, 1))")]
    [InlineData(TimeUnit.SoYear, "DATEFROMPARTS(YEAR(x), 1, 1)")]
    [InlineData(TimeUnit.EoYear, "DATEFROMPARTS(YEAR(x), 12, 31)")]
    public void Time_steps(TimeUnit unit, string expected) => Assert.Equal(expected, Formatting.Time(unit, "x"));

    [Fact]
    public void Steps_wrap_in_order()
    {
        var steps = new[]
        {
            new FormatStep { Kind = FormatKind.Time, Unit = TimeUnit.SoMonth },
            new FormatStep { Kind = FormatKind.Convert, Type = "nvarchar(10)", Style = "23" },
            new FormatStep { Kind = FormatKind.Coalesce, Fallbacks = "n/a" }
        };
        Assert.Equal("COALESCE(CONVERT(nvarchar(10), DATEFROMPARTS(YEAR(o.Created), MONTH(o.Created), 1), 23), N'n/a')",
            Formatting.Apply(steps, "o.Created"));
    }

    [Fact]
    public void Coalesce_fallbacks_keep_commas_in_quotes_and_brackets() =>
        Assert.Equal("COALESCE(x, 'a, b', ISNULL(y, z), 0)",
            Formatting.Wrap(new FormatStep { Kind = FormatKind.Coalesce, Fallbacks = "'a, b', =ISNULL(y, z), 0" }, "x"));

    // ───────────────────────────── import ─────────────────────────────

    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = new[] { Col("Id", key: true), Col("Total", "decimal(18,2)"), Col("Created", "datetime2"), Col("Tags", "nvarchar(200)") },
        ["dbo.Customers"] = new[] { Col("Id", key: true), Col("Name", "nvarchar(50)") }
    });

    /// <summary>The round trip of <see cref="ImportCheck.RoundTrip"/>. Returns the first output column.</summary>
    private static async Task<OutputColumn> RoundTrip(string select, string expected) =>
        (await Check.RoundTrip(select, expected)).Query.Parts[0].Outputs[0];

    [Fact]
    public async Task Convert_with_style_becomes_a_step()
    {
        var output = await RoundTrip("SELECT CONVERT(varchar(10), o.Created, 23) AS Day FROM dbo.Orders o",
            "SELECT CONVERT(varchar(10), o.Created, 23) AS Day FROM dbo.Orders AS o;");
        Assert.NotNull(output.Ref);
        var step = Assert.Single(output.Steps);
        Assert.Equal(FormatKind.Convert, step.Kind);
        Assert.Equal("varchar(10)", step.Type);
        Assert.Equal("23", step.Style);
    }

    [Fact]
    public async Task Nested_wrappers_become_steps_innermost_first()
    {
        var output = await RoundTrip("SELECT COALESCE(TRY_CAST(o.Tags AS int), 0) AS TagNumber FROM dbo.Orders o",
            "SELECT COALESCE(TRY_CAST(o.Tags AS int), 0) AS TagNumber FROM dbo.Orders AS o;");
        Assert.Equal(new[] { FormatKind.TryCast, FormatKind.Coalesce }, output.Steps.Select(s => s.Kind));
        Assert.Equal("0", output.Steps[1].Fallbacks);
    }

    [Theory]
    [InlineData("DATEFROMPARTS(YEAR(o.Created), MONTH(o.Created), 1)", TimeUnit.SoMonth)]
    [InlineData("EOMONTH(DATEFROMPARTS(YEAR(o.Created), DATEPART(QUARTER, o.Created) * 3, 1))", TimeUnit.EoQuarter)]
    [InlineData("DATEADD(DAY, 6 - DATEDIFF(DAY, 0, o.Created) % 7, CAST(o.Created AS date))", TimeUnit.EoWeek)]
    [InlineData("DATEFROMPARTS(YEAR(o.Created), 12, 31)", TimeUnit.EoYear)]
    [InlineData("DATEPART(ISO_WEEK, o.Created)", TimeUnit.Week)]
    public async Task Time_forms_become_time_steps(string expression, TimeUnit unit)
    {
        var output = await RoundTrip($"SELECT {expression} AS Period FROM dbo.Orders o",
            $"SELECT {expression} AS Period FROM dbo.Orders AS o;");
        Assert.NotNull(output.Ref);
        var step = Assert.Single(output.Steps);
        Assert.Equal(unit, step.Unit);
    }

    [Fact]
    public async Task Year_function_reads_as_the_year_step()
    {
        var output = await RoundTrip("SELECT YEAR(o.Created) AS Y FROM dbo.Orders o",
            "SELECT DATEPART(YEAR, o.Created) AS Y FROM dbo.Orders AS o;");
        Assert.Equal(TimeUnit.Year, Assert.Single(output.Steps).Unit);
    }

    [Fact]
    public async Task Collate_on_a_column_is_a_step()
    {
        var output = await RoundTrip("SELECT o.Tags COLLATE Latin1_General_CS_AS AS Tags FROM dbo.Orders o",
            "SELECT o.Tags COLLATE Latin1_General_CS_AS AS Tags FROM dbo.Orders AS o;");
        Assert.Equal("Latin1_General_CS_AS", Assert.Single(output.Steps).Collation);
    }

    [Fact]
    public async Task Formatting_inside_an_aggregate_and_in_the_group_by()
    {
        var (result, generated) = await Check.Import(
            "SELECT YEAR(o.Created) AS Y, SUM(COALESCE(o.Total, 0)) AS Revenue FROM dbo.Orders o GROUP BY YEAR(o.Created)");
        Assert.Equal(Flat("""
            SELECT DATEPART(YEAR, o.Created) AS Y, SUM(COALESCE(o.Total, 0)) AS Revenue
            FROM dbo.Orders AS o
            GROUP BY DATEPART(YEAR, o.Created);
            """), Flat(generated));
        var revenue = result.Query.Parts[0].Outputs[1];
        Assert.Equal(Aggregate.Sum, revenue.Agg);
        Assert.Equal(FormatKind.Coalesce, Assert.Single(revenue.Steps).Kind);
    }

    [Fact]
    public async Task A_join_comparing_columns_with_collate_stays_a_column_condition()
    {
        var (result, generated) = await Check.Import(
            "SELECT o.Id FROM dbo.Orders o LEFT JOIN dbo.Customers c ON o.Tags = c.Name COLLATE SQL_Latin1_General_CP1_CI_AS");
        Assert.Contains("ON o.Tags = c.Name COLLATE SQL_Latin1_General_CP1_CI_AS", Flat(generated));
        var join = Assert.Single(result.Query.Parts[0].Joins);
        var condition = Assert.IsType<ColumnCondition>(Assert.Single(join.Conditions));
        Assert.Equal("o", join.First.Alias);
        Assert.Equal("Name", condition.RightColumn?.Column);
        Assert.Equal("SQL_Latin1_General_CP1_CI_AS", condition.Collation);
        Assert.Equal(generated, (await Check.Import(generated)).Sql);
    }

    [Fact]
    public async Task Moving_a_query_to_another_database_keeps_two_part_names()
    {
        var query = await Check.Open("SELECT o.Id FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.Id");
        query.MoveTo("Shop-fi");
        Assert.Equal("Shop-fi", query.Database);
        Assert.DoesNotContain("Shop.", SqlGenerator.Generate(query)); // no three-part names: all tables moved together
    }

    [Fact]
    public void An_empty_sql_condition_keeps_the_sql_valid()
    {
        var q = new Query();
        var t = new BuilderTable { Database = "Shop", Schema = "dbo", Name = "Orders", Alias = "o", OwnColumns = All(Col("Id")) };
        q.Parts[0].Tables.Add(t);
        q.Parts[0].Filters.Add(new SqlCondition { Sql = "  " });
        Assert.Contains("WHERE 1 = 1", Flat(SqlGenerator.Generate(q)));
    }
}
