using LeanSQL.Builder;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The columns of a CTE that reads a CTE that reads a CTE: the time must not multiply with each one.</summary>
public class BlockColumnsTests
{
    private const int Columns = 20;

    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>
    {
        ["dbo.Wide"] = Enumerable.Range(1, Columns).Select(i => new BuilderColumn { Name = $"C{i}", Type = i == 7 ? "date" : "int" }).ToList()
    });

    [Theory]
    [InlineData("SELECT {0} FROM {1} AS a")]
    [InlineData("SELECT {0} FROM {1} AS a INNER JOIN {1} AS b ON b.C1 = a.C1")]
    public async Task A_long_chain_of_CTEs_opens_immediately(string select)
    {
        var list = string.Join(", ", Enumerable.Range(1, Columns).Select(i => $"a.C{i}"));
        var ctes = Enumerable.Range(1, 25).Select(i => $"T{i} AS ({string.Format(select, list, i == 1 ? "dbo.Wide" : $"T{i - 1}")})");
        var sql = $"WITH {string.Join(", ", ctes)} SELECT {list} FROM T25 AS a";

        var (result, _) = await Task.Run(() => Check.Import(sql)).WaitAsync(TimeSpan.FromSeconds(10));

        var last = result.Query.Ctes[^1].ResultColumns();
        Assert.Equal(Columns, last.Count);
        Assert.Equal("date", last[6].Type);
    }
}
