using System.Text.RegularExpressions;
using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.Merge;
using Xunit;
using static LeanSQL.Tests.QueryMergeTests;

namespace LeanSQL.Tests;

/// <summary>
/// Each type of query goes into each type of target, in each way that is possible, also from a different database. The other tests examine
/// the exact SQL. This one finds a combination that gives SQL with an error, or a table of the incorrect database.
/// </summary>
public class QueryMergeEveryUseTests
{
    private const string Ids = "SELECT o.CustomerId, o.Status FROM dbo.Orders AS o";
    private const string To = "SELECT c.CustomerId, c.Status FROM dbo.Customers AS c";

    private static readonly string[] Added =
    {
        PerCustomer,
        $"DECLARE @n int = 1; WITH src AS ({Ids}) SELECT s.CustomerId, s.Status FROM src AS s WHERE s.Status > @n ORDER BY s.Status",
        $"{Ids} UNION {To}",
        "SELECT TOP (5) o.CustomerId, o.Status FROM dbo.Orders AS o ORDER BY o.Id DESC",
        $"WITH src AS ({Ids}) {Ids} WHERE o.Id + 1 IN (SELECT src.Status FROM src) OR o.Id + 2 > (SELECT MAX(x.Id) FROM dbo.Orders AS x)",
        "SELECT o.CustomerId, s.value FROM dbo.Orders AS o CROSS APPLY STRING_SPLIT(o.Tags, ',') AS s"
    };

    private static readonly string[] Changed =
    {
        To,
        $"DECLARE @n int = 2; WITH src AS ({To}) SELECT s.CustomerId, s.Status FROM src AS s WHERE s.Status > @n ORDER BY s.CustomerId",
        $"{To} WHERE c.Status = 1 OR c.Status = 2 ORDER BY c.Name",
        "SELECT c.Status, COUNT(c.CustomerId) AS N FROM dbo.Customers AS c GROUP BY c.Status",
        $"{To} UNION ALL {To}"
    };

    public static TheoryData<string, string, bool> Pairs()
    {
        var pairs = new TheoryData<string, string, bool>();
        foreach (var from in Added)
            foreach (var to in Changed)
            {
                pairs.Add(from, to, false);
                pairs.Add(from, to, true);
            }
        return pairs;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public async Task Each_use_gives_correct_names(string added, string changed, bool otherDatabase)
    {
        var (from, to) = (await Open(added), await Open(changed));
        if (otherDatabase) from.MoveTo("Other");
        var before = (From: SqlGenerator.Generate(from), To: SqlGenerator.Generate(to));
        var merge = new QueryMerge(from, "Late", to, "Customers");
        Assert.Null(merge.WhyNot);

        foreach (var target in merge.Targets)
            foreach (var result in Uses(merge, target))
            {
                var sql = SqlGenerator.Generate(result.Query);
                var ctes = result.Query.Ctes.Select(c => c.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Assert.Equal(result.Query.Ctes.Count, ctes.Count);
                Assert.All(StatementUses.Of(SqlImport.Parse(sql)).TablesWithoutSchema, name => Assert.Contains(name, ctes));

                var variables = Regex.Matches(sql, @"DECLARE (@\w+)").Select(m => m.Groups[1].Value).ToList();
                Assert.Equal(variables.Count, variables.Distinct().Count());

                Assert.All(result.Query.AllBlocks(), CheckColumns);
                Assert.Single(result.Query.Parts.Select(p => p.ColumnCount).Distinct());
                Assert.Equal(OwnTables(before.To) + (otherDatabase ? 0 : OwnTables(before.From)), OwnTables(sql));
                Assert.Equal(sql, SqlGenerator.Generate(QueryCopy.Of(result.Query)));
            }
        Assert.Equal(before, (SqlGenerator.Generate(from), SqlGenerator.Generate(to)));
    }

    /// <summary>Each column that the block reads still exists in its source, and each source has its own alias.</summary>
    private static void CheckColumns(QueryBlock block)
    {
        var used = block.Outputs.Where(o => o.Ref != null).Select(o => o.Ref!)
            .Concat(block.Filters.Concat(block.GroupFilters).Concat(block.Joins.SelectMany(j => j.Conditions)).SelectMany(c => c.UsedColumns));
        Assert.All(used, c => Assert.True(!c.Table.HasAllColumns || c.Table.Column(c.Column) != null, $"{c} is not there now."));
        Assert.Equal(block.Tables.Count, block.Tables.Select(t => t.Alias).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var columns = block.ResultColumns();
        Assert.Equal(columns.Count, columns.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    /// <summary>All uses that are possible for this block.</summary>
    private static IEnumerable<MergeResult> Uses(QueryMerge merge, QueryBlock target)
    {
        var pairs = merge.SuggestedPairs(target);
        var show = merge.FixedColumns(target) != null
            ? new List<string>()
            : merge.Columns.Select(c => c.Name).Where(n => pairs.All(p => p.Column != n)).ToList();
        foreach (var kind in Enum.GetValues<MergeKind>())
            yield return merge.Apply(new MergeChoices(kind, target, "Late", JoinKind.Left, pairs, show));

        if (merge.WhyNoFilter(target) == null && merge.SuggestedFilter(target) is { } pair)
            foreach (var not in new[] { false, true })
                yield return merge.ApplyFilter(new FilterChoices(target, "Late", pair, not));

        if (merge.WhyNoUnion(target) == null)
            foreach (var op in Enum.GetValues<SetOperator>())
                yield return merge.ApplyUnion(new UnionChoices("Late", op));
    }

    /// <summary>The number of tables in the database of the query, thus without the name of a database.</summary>
    private static int OwnTables(string sql) => Regex.Matches(sql, @"(?<!Other\.)\bdbo\.").Count;
}
