using LeanSQL.Builder;
using Xunit;
using static LeanSQL.Tests.ImportCheck;

namespace LeanSQL.Tests;

/// <summary>One block of a query alone: what runs, and which blocks cannot run.</summary>
public class IsolationTests
{
    private static BuilderColumn Col(string name, string type = "int") => new() { Name = name, Type = type };

    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = new[] { Col("Id"), Col("CustomerId"), Col("Tags", "nvarchar(200)") },
        ["dbo.Customers"] = new[] { Col("Id"), Col("Name", "nvarchar(50)") }
    });

    private const string Orders = "SELECT o.Id FROM dbo.Orders AS o";

    private static async Task<Query> Open(string sql) => (await Check.Import(sql)).Result.Query;

    private static string Alone(Query q, QueryBlock block)
    {
        Assert.Null(Isolation.WhyNot(q, block));
        return Flat(Isolation.Sql(q, block));
    }

    // ───────────────────────────── what runs ─────────────────────────────

    [Fact]
    public async Task A_cte_runs_with_the_variables_and_only_the_ctes_it_needs()
    {
        var q = await Open($"DECLARE @n int = 1; WITH a AS ({Orders}), x AS ({Orders}), b AS (SELECT a.Id FROM a AS a WHERE a.Id > @n), " +
                           "c AS (SELECT b.Id FROM b AS b) SELECT c.Id FROM c AS c ORDER BY c.Id");
        const string a = "a AS ( SELECT o.Id FROM dbo.Orders AS o )";
        const string b = "b AS ( SELECT a.Id FROM a AS a WHERE a.Id > @n )";
        Assert.Equal($"DECLARE @n int = 1; WITH {a} SELECT * FROM a;", Alone(q, q.Ctes[0]));
        Assert.Equal($"DECLARE @n int = 1; WITH {a}, {b} SELECT * FROM b;", Alone(q, q.Ctes[2]));
        Assert.Equal($"DECLARE @n int = 1; WITH {a}, {b}, c AS ( SELECT b.Id FROM b AS b ) SELECT * FROM c;", Alone(q, q.Ctes[3]));
    }

    [Fact]
    public async Task A_recursive_cte_runs()
    {
        var q = await Open("WITH r AS (SELECT 1 AS N UNION ALL SELECT r.N + 1 FROM r WHERE r.N < 5) SELECT r.N FROM r");
        Assert.Equal("WITH r AS ( SELECT 1 AS N UNION ALL SELECT r.N + 1 FROM r WHERE r.N < 5 ) SELECT * FROM r;", Alone(q, q.Ctes[0]));
    }

    [Fact]
    public async Task Column_names_after_the_name_of_a_cte_stay()
    {
        var q = await Open($"WITH src (Id2) AS ({Orders} UNION {Orders}) SELECT src.Id2 FROM src");
        Assert.StartsWith("WITH src (Id2) AS (", Alone(q, q.Ctes[0]));
    }

    [Fact]
    public async Task A_kept_select_brings_the_cte_that_it_names()
    {
        var q = await Open($"WITH a AS ({Orders}), k AS (SELECT a.Id FROM a UNION SELECT 1) SELECT k.Id FROM k");
        Assert.True(q.Ctes[1].IsRaw);
        Assert.Contains("WITH a AS (", Alone(q, q.Ctes[1]));
    }

    [Fact]
    public async Task A_part_of_a_union_runs_without_the_order_by_of_the_result()
    {
        var q = await Open($"{Orders} UNION ALL SELECT c.Id FROM dbo.Customers AS c ORDER BY Id OFFSET 0 ROWS");
        Assert.Equal("SELECT c.Id FROM dbo.Customers AS c;", Alone(q, q.Parts[1]));
    }

    [Fact]
    public async Task A_subselect_runs()
    {
        var q = await Open($"WITH a AS ({Orders}) SELECT s.Id FROM (SELECT a.Id FROM a AS a) AS s");
        Assert.Equal("WITH a AS ( SELECT o.Id FROM dbo.Orders AS o ) SELECT a.Id FROM a AS a;", Alone(q, q.Parts[0].Tables[0].Block!));
    }

    // ───────────────────────────── what cannot run ─────────────────────────────

    /// <summary>The subselect of "FROM dbo.Orders AS o WHERE EXISTS (…)".</summary>
    private static async Task<(Query Query, QueryBlock Subselect)> Exists(string subselect)
    {
        var q = await Open($"{Orders} WHERE EXISTS ({subselect})");
        return (q, q.Parts[0].Subqueries().Single());
    }

    [Theory]
    [InlineData("SELECT c.Id FROM dbo.Customers AS c WHERE c.Id = o.CustomerId", "o.CustomerId")]
    [InlineData("SELECT c.Id FROM dbo.Customers AS c WHERE c.Id + o.CustomerId > 1", "o.CustomerId")]
    [InlineData("SELECT o.CustomerId + 1 AS X FROM dbo.Customers AS c", "o.CustomerId")]
    [InlineData("SELECT c.Id FROM dbo.Customers AS c WHERE c.Id = o.CustomerId UNION SELECT 1", "o.CustomerId")]
    [InlineData("SELECT c.Id FROM dbo.Customers AS c WHERE c.Id = o.CustomerId AND EXISTS (SELECT o.Id FROM dbo.Orders AS o)", "o.CustomerId")]
    [InlineData("SELECT s.value FROM dbo.Customers AS c CROSS APPLY STRING_SPLIT(o.Tags, ',') AS s", "o.Tags")]
    public async Task A_subselect_that_uses_the_outer_query_is_refused(string subselect, string column)
    {
        var (q, sub) = await Exists(subselect);
        Assert.Equal($"It uses {column} from Main query, so it can't run alone.", Isolation.WhyNot(q, sub));
    }

    [Theory]
    [InlineData("SELECT c.Id FROM dbo.Customers AS c")]
    [InlineData("SELECT o.Id FROM dbo.Orders AS o WHERE o.Id > 1")] // its own o
    public async Task Other_subselects_can_run(string subselect)
    {
        var (q, sub) = await Exists(subselect);
        Assert.Equal(subselect + ";", Alone(q, sub));
    }

    [Fact]
    public async Task An_inner_subselect_can_use_the_block_that_runs()
    {
        var (q, middle) = await Exists(
            "SELECT c.Id FROM dbo.Customers AS c WHERE EXISTS (SELECT p.Id FROM dbo.Orders AS p WHERE p.CustomerId = c.Id)");
        Assert.Null(Isolation.WhyNot(q, middle));
        Assert.Equal($"It uses c.Id from {middle.Name}, so it can't run alone.", Isolation.WhyNot(q, middle.Subqueries().Single()));
    }

    [Fact]
    public async Task The_main_query_and_an_empty_block_do_not_run_alone()
    {
        var q = await Open(Orders);
        Assert.Equal("Open a CTE or a subselect first.", Isolation.WhyNot(q, q.Parts[0]));
        Assert.Equal("Add tables to it first.", Isolation.WhyNot(q, q.AddCte()));
    }

    // ───────────────────────────── the way back from the history ─────────────────────────────

    [Fact]
    public async Task The_query_still_gives_the_SQL_of_its_runs_until_it_changes()
    {
        var q = await Open($"WITH a AS ({Orders}) SELECT a.Id FROM a");
        var full = SqlGenerator.Generate(q, signed: true, layout: true);
        var alone = Isolation.Sql(q, q.Ctes[0]);
        q.Parts[0].Tables[0].X += 200; // the position of a box is not a change of the query
        Assert.True(Isolation.StillGives(q, full));
        Assert.True(Isolation.StillGives(q, SqlGenerator.Generate(q, signed: true)));
        Assert.True(Isolation.StillGives(q, alone));

        q.Ctes[0].Name = "b";
        Assert.False(Isolation.StillGives(q, full));
        Assert.False(Isolation.StillGives(q, alone));
    }
}
