using LeanSQL.Services;
using LeanSQL.Services.Plans;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The Performance Analyzer in Messages: one line of totals, the label of the plan row, and estimated plans.</summary>
public class AnalyzerMessagesTests
{
    private static MessageLine Line(string text, bool isError = false) => new(text, isError);

    /// <summary>The messages of a Detailed run of one SELECT, as SQL Server sends them.</summary>
    private static List<MessageLine> DetailedRun() => new()
    {
        Line("SQL Server parse and compile time: \r\n   CPU time = 0 ms, elapsed time = 4 ms."),
        Line("(1,000 rows affected)"),
        Line("Table 'Orders'. Scan count 1, logical reads 80, physical reads 0, page server reads 0, read-ahead reads 0, " +
             "page server read-ahead reads 0, lob logical reads 5369, lob physical reads 0."),
        Line("Text of a PRINT: Table 'Orders' is ready"),
        Line("\r\n SQL Server Execution Times:\r\n   CPU time = 16 ms,  elapsed time = 2763 ms.")
    };

    [Fact]
    public void One_line_of_totals_replaces_the_statistics()
    {
        var messages = DetailedRun();
        var io = AnalyzerMessages.TakeStatistics(messages);

        Assert.Equal(5449L, io.AllLogicalReads);
        Assert.Equal(new[]
        {
            "(1,000 rows affected)",
            "Text of a PRINT: Table 'Orders' is ready",
            "Performance Analyzer: 5,449 logical reads from 1 table · CPU 16 ms · elapsed 2.8 s · compile 4 ms (details in Reads & time)"
        }, messages.Select(m => m.Text));
    }

    [Fact]
    public void Without_statistics_the_messages_do_not_change()
    {
        var messages = new List<MessageLine> { Line("(1 row affected)"), Line("Table 'Orders'. Scan count 1", isError: true) };
        Assert.Empty(AnalyzerMessages.TakeStatistics(messages).Tables);
        Assert.Equal(2, messages.Count);
    }

    [Fact]
    public void The_row_of_the_plan_gets_a_label()
    {
        Assert.Equal("(2 rows affected)", AnalyzerMessages.RowCount(2, isPlanRow: false));
        Assert.Equal("(1 row affected)", AnalyzerMessages.RowCount(1, isPlanRow: false));
        Assert.Equal("(1 row affected) · Performance Analyzer (the plan's row)", AnalyzerMessages.RowCount(1, isPlanRow: true));
    }

    [Fact]
    public void The_messages_of_an_estimated_plan_go_below_those_of_the_last_run()
    {
        var run = new[] { Line("(5 rows affected)") };
        var estimate = new[] { Line("Completion time") };
        Assert.Equal(new[] { "(5 rows affected)", AnalyzerMessages.EstimateHeading, "Completion time" },
            AnalyzerMessages.Below(run, AnalyzerMessages.EstimateHeading, estimate).Select(m => m.Text));
        Assert.Same(estimate, AnalyzerMessages.Below(Array.Empty<MessageLine>(), AnalyzerMessages.EstimateHeading, estimate));
    }

    [Fact]
    public void The_messages_of_a_block_go_below_those_of_the_last_run()
    {
        var run = new[] { Line("(5 rows affected)") };
        var block = new[] { Line("(2 rows affected)") };
        Assert.Equal(new[] { "(5 rows affected)", "── src only ──", "(2 rows affected)" },
            AnalyzerMessages.Below(run, AnalyzerMessages.AloneHeading("src"), block).Select(m => m.Text));
    }

    [Theory]
    [InlineData(RunMode.Normal, true)]
    [InlineData(RunMode.Analyzer, true)]
    [InlineData(RunMode.Detailed, true)]
    [InlineData(RunMode.Preview, true)]
    [InlineData(RunMode.EstimatedPlan, false)]
    public void Only_an_estimated_plan_keeps_the_results(RunMode mode, bool replaces) => Assert.Equal(replaces, mode.ReplacesResults());
}
