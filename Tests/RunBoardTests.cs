using LeanSQL.Services.Plans;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The Client statistics board: the numbers for each query, "SQL changed", and the rules for comparisons and averages.</summary>
public class RunBoardTests
{
    private static ClientStatistics Stats(double totalMs, RunMode mode = RunMode.Analyzer) =>
        new(DateTime.Now, mode, 10, 1, 1, 100, 1000, 1, TimeSpan.FromMilliseconds(totalMs), TimeSpan.FromMilliseconds(totalMs / 2));

    private static readonly IoStatistics SomeIo = new(Array.Empty<TableReads>(), 100, 200, 0, 0);

    [Fact]
    public void Runs_are_numbered_per_query_and_marked_when_the_sql_changed()
    {
        RunBoard.Reset();
        int a = RunBoard.NewQueryId(), b = RunBoard.NewQueryId();
        var a1 = RunBoard.Add(a, "Query 1", "SELECT 1", Stats(1000), null);
        var b1 = RunBoard.Add(b, "Query 2", "SELECT 2", Stats(500), null);
        var a2 = RunBoard.Add(a, "Query 1", "SELECT   1\n", Stats(800), null); // whitespace is not an edit
        var a3 = RunBoard.Add(a, "Query 1", "SELECT 1 WHERE 1 = 1", Stats(400), null);

        Assert.Equal((1, 1, 2, 3), (a1.Number, b1.Number, a2.Number, a3.Number));
        Assert.False(a2.SqlChanged);
        Assert.True(a3.SqlChanged);

        var groups = RunBoard.Groups(b);
        Assert.Equal(b, groups[0].QueryId); // the current query first
        Assert.True(groups[0].IsCurrent);
        Assert.Equal(3, groups[1].Runs.Count);
    }

    [Fact]
    public void Comparison_crosses_sql_changes_only_when_the_setting_says_so()
    {
        RunBoard.Reset();
        var q = RunBoard.NewQueryId();
        var r1 = RunBoard.Add(q, "Q", "SELECT 1", Stats(1000), null);
        var r2 = RunBoard.Add(q, "Q", "SELECT 2", Stats(500), null);
        var r3 = RunBoard.Add(q, "Q", "SELECT 2", Stats(450), null);
        var g = RunBoard.Groups(q)[0];

        Assert.Same(r1, BoardRules.ComparedWith(g, r2, acrossSqlChanges: true, serverNumbers: false));
        Assert.Null(BoardRules.ComparedWith(g, r2, acrossSqlChanges: false, serverNumbers: false));
        Assert.Same(r2, BoardRules.ComparedWith(g, r3, acrossSqlChanges: false, serverNumbers: false));

        Assert.Equal(3, BoardRules.Averaged(g, acrossSqlChanges: true).Count);
        Assert.Equal(new[] { r2, r3 }, BoardRules.Averaged(g, acrossSqlChanges: false));
    }

    [Fact]
    public void Server_numbers_compare_with_the_previous_detailed_run()
    {
        RunBoard.Reset();
        var q = RunBoard.NewQueryId();
        var d1 = RunBoard.Add(q, "Q", "SELECT 1", Stats(1000, RunMode.Detailed), SomeIo);
        RunBoard.Add(q, "Q", "SELECT 1", Stats(900), null);
        var d3 = RunBoard.Add(q, "Q", "SELECT 1", Stats(800, RunMode.Detailed), SomeIo);
        var g = RunBoard.Groups(q)[0];
        Assert.Same(d1, BoardRules.ComparedWith(g, d3, acrossSqlChanges: true, serverNumbers: true));
    }

    [Fact]
    public void The_board_keeps_the_last_twenty_runs_and_numbering_goes_on()
    {
        RunBoard.Reset();
        var q = RunBoard.NewQueryId();
        BoardRun last = null!;
        for (var i = 0; i < 25; i++) last = RunBoard.Add(q, "Q", "SELECT 1", Stats(100), null);
        var g = RunBoard.Groups(q)[0];
        Assert.Equal(RunBoard.Capacity, g.Runs.Count);
        Assert.Equal(25, last.Number);
        Assert.Equal(6, g.Runs[0].Number);
    }

    [Theory]
    [InlineData(1000, 1200, 50, true)]   // 17% faster
    [InlineData(1000, 1050, 50, null)]   // less than 10%
    [InlineData(40, 80, 50, null)]       // too small to be important
    [InlineData(1300, 1000, 50, false)]  // slower
    public void Arrows_need_a_real_change(double now, double before, double min, bool? faster) =>
        Assert.Equal(faster, BoardRules.Faster(now, before, min));
}
