using LeanSQL.Builder;
using Xunit;
using static LeanSQL.Tests.ImportCheck;

namespace LeanSQL.Tests;

/// <summary>A copy of a query is the same query, but it shares nothing with the original. One block can become its own query.</summary>
public class QueryCopyTests
{
    private static BuilderColumn Col(string name, string type = "int") => new() { Name = name, Type = type };

    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>(StringComparer.OrdinalIgnoreCase)
    {
        ["dbo.Orders"] = new[] { Col("Id"), Col("CustomerId"), Col("Total", "decimal(18,2)"), Col("Tags", "nvarchar(200)") },
        ["dbo.Customers"] = new[] { Col("Id"), Col("Name", "nvarchar(50)") }
    });

    private const string Orders = "SELECT o.Id FROM dbo.Orders AS o";
    private const string Joined = "FROM dbo.Orders AS o LEFT JOIN dbo.Customers AS c ON c.Id = o.CustomerId AND c.Id > 1";

    private static async Task<Query> Open(string sql) => (await Check.Import(sql)).Result.Query;

    /// <summary>The SQL with the positions of the boxes.</summary>
    private static string Full(Query q) => SqlGenerator.Generate(q, signed: true, layout: true);

    // ───────────────────────────── the full query ─────────────────────────────

    [Theory]
    [InlineData($"SELECT o.Id, c.Name {Joined} WHERE o.Id IN (1, 2) AND (o.Id > 5 OR c.Id < 3) ORDER BY o.Total DESC")]
    [InlineData($"SELECT c.Name, COUNT(*) AS N, SUM(o.Total) AS T {Joined} GROUP BY c.Name HAVING COUNT(o.Id) > 10 ORDER BY T DESC")]
    [InlineData($"SELECT DISTINCT CASE WHEN o.Id > 5 AND c.Id = o.Id THEN 'a' ELSE 'b' END AS Kind, COALESCE(c.Name, '-') AS Name {Joined}")]
    [InlineData($"SELECT TOP (5) WITH TIES o.Id, o.Total + 1 AS More {Joined} ORDER BY o.Id")]
    [InlineData($"WITH a AS ({Orders}), b AS (SELECT a.Id FROM a AS a) SELECT b.Id FROM b AS b WHERE b.Id IN ({Orders})")]
    [InlineData($"SELECT s.Id FROM (SELECT x.Id FROM ({Orders}) AS x) AS s WHERE EXISTS (SELECT c.Id FROM dbo.Customers AS c WHERE c.Id = s.Id)")]
    [InlineData($"{Orders} UNION SELECT c.Id FROM dbo.Customers AS c EXCEPT {Orders} ORDER BY Id OFFSET 1 ROWS")]
    [InlineData("SELECT o.Id, s.value FROM dbo.Orders AS o CROSS APPLY STRING_SPLIT(o.Tags, ',') AS s")]
    [InlineData("SELECT o.Id, x.Name FROM dbo.Orders AS o OUTER APPLY (SELECT c.Name FROM dbo.Customers AS c WHERE c.Id = o.CustomerId) AS x")]
    [InlineData($"DECLARE @a int = 1; DECLARE @b int = @a; {Orders} WHERE o.Id > @b")]
    [InlineData($"DECLARE @a int = 1; SET @a = @a + 1; {Orders} WHERE o.Id > @a")]
    [InlineData($"WITH src (Id2) AS ({Orders} UNION {Orders}) SELECT src.Id2 FROM src")]
    public async Task A_copy_is_equal_and_shares_nothing(string sql)
    {
        var original = await Open(sql);
        var before = Full(original);
        var copy = QueryCopy.Of(original);
        Assert.Equal(before, Full(copy));

        ChangeAll(original);
        Assert.Equal(before, Full(copy));

        var changed = Full(original);
        ChangeAll(copy);
        Assert.Equal(changed, Full(copy)); // each reference in the copy follows the sources of the copy
        Assert.Equal(changed, Full(original));
    }

    /// <summary>Changes items of all types. The SQL has a new alias at each position that refers to a source.</summary>
    private static void ChangeAll(Query q)
    {
        foreach (var block in q.AllBlocks().ToList())
        {
            foreach (var table in block.Tables)
            {
                table.Alias += "9";
                table.X += 10;
            }
            foreach (var condition in block.Filters.Concat(block.GroupFilters).Concat(block.Joins.SelectMany(j => j.Conditions)))
            {
                condition.Connector = "OR";
                if (condition is ColumnCondition { RightColumn: null } c) c.Value += "9";
            }
            foreach (var output in block.Outputs) output.Alias = "z" + output.Alias;
            foreach (var leg in block.Outputs.Where(o => o.Case != null).SelectMany(o => o.Case!.Legs)) leg.Then += "9";
            if (block.IsRaw) block.RawSql += " -- changed";
            block.Distinct = !block.Distinct;
        }
        foreach (var cte in q.Ctes) cte.Name += "9";
        foreach (var variable in q.Variables.Items) variable.Value += "9";
        foreach (var sort in q.OrderBy) sort.Descending = !sort.Descending;
        for (var i = 0; i < q.SetOps.Count; i++) q.SetOps[i] = SetOperator.UnionAll;
        q.Variables.Setup += " ";
        q.Suffix += " ";
    }

    [Fact]
    public async Task A_new_subselect_in_a_copy_gets_a_free_name()
    {
        var copy = QueryCopy.Of(await Open($"SELECT s.Id FROM ({Orders}) AS s WHERE s.Id IN ({Orders})"));
        var names = copy.AllBlocks().Where(b => b.Role == BlockRole.Subquery).Select(b => b.Name).ToList();
        Assert.DoesNotContain(copy.NewSubquery(copy.Parts[0]).Name, names);
    }

    // ───────────────────────────── one block as its own query ─────────────────────────────

    private static string Own(Query q, QueryBlock block)
    {
        var before = Full(q);
        Assert.Null(Isolation.WhyNot(q, block));
        var own = QueryCopy.OfBlock(q, block);
        Assert.Equal(before, Full(q));
        return Flat(SqlGenerator.Generate(own));
    }

    [Fact]
    public async Task A_cte_takes_the_variables_and_the_ctes_it_needs()
    {
        var q = await Open($"DECLARE @n int = 1; WITH a AS ({Orders}), x AS ({Orders}), b AS (SELECT a.Id FROM a AS a WHERE a.Id > @n) " +
                           "SELECT b.Id FROM b AS b ORDER BY b.Id");
        Assert.Equal($"DECLARE @n int = 1; WITH a AS ( {Orders} ) SELECT a.Id FROM a AS a WHERE a.Id > @n;", Own(q, q.Ctes[2]));
    }

    [Fact]
    public async Task A_subselect_and_a_part_become_the_main_query()
    {
        var q = await Open($"SELECT s.Id FROM ({Orders} WHERE o.Id > 1) AS s UNION ALL SELECT c.Id FROM dbo.Customers AS c ORDER BY Id");
        Assert.Equal($"{Orders} WHERE o.Id > 1;", Own(q, q.Parts[0].Tables[0].Block!));
        Assert.Equal("SELECT c.Id FROM dbo.Customers AS c;", Own(q, q.Parts[1]));
    }

    [Fact]
    public async Task A_kept_select_stays_as_written()
    {
        var q = await Open($"WITH a AS ({Orders}), k AS (SELECT a.Id FROM a UNION SELECT 1) SELECT k.Id FROM k AS k");
        Assert.Equal($"WITH a AS ( {Orders} ) SELECT a.Id FROM a UNION SELECT 1;", Own(q, q.Ctes[1]));
    }

    [Theory]
    [InlineData("WITH r AS (SELECT 1 AS N UNION ALL SELECT r.N + 1 FROM r WHERE r.N < 5) SELECT r.N FROM r AS r",
        "WITH r AS ( SELECT 1 AS N UNION ALL SELECT r.N + 1 FROM r WHERE r.N < 5 ) SELECT * FROM r AS r;")]
    [InlineData($"WITH src (Id2) AS ({Orders}) SELECT src.Id2 FROM src AS src",
        $"WITH src (Id2) AS ( {Orders} ) SELECT * FROM src AS s;")]
    public async Task A_cte_that_needs_its_name_stays_a_cte(string sql, string expected)
    {
        var q = await Open(sql);
        Assert.Equal(expected, Own(q, q.Ctes[0]));
    }

    [Fact]
    public async Task It_runs_in_the_database_of_the_full_query()
    {
        var q = await Open("WITH a AS (SELECT o.Id FROM Other.dbo.Orders AS o) SELECT a.Id FROM a AS a");
        var own = QueryCopy.OfBlock(q, q.Ctes[0]);
        Assert.Equal("Shop", own.Database);
        Assert.Equal("SELECT o.Id FROM Other.dbo.Orders AS o;", Flat(SqlGenerator.Generate(own)));
    }
}
