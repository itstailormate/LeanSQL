using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The texts of a run in Messages, and the line that a double-click on an error opens.</summary>
public class RunMessagesTests
{
    private static MessageLine Error(string sql, string? procedure, int line, int startLine = 0, int lineOffset = 0) =>
        RunMessages.Error(8134, 16, 1, procedure, line, "Divide by zero.", new SqlBatch(sql, startLine, 1), lineOffset);

    [Theory]
    [InlineData("step 3", "step 3")]
    [InlineData("  step 3:\r\n\tindexes  ", "step 3: indexes")]
    [InlineData("", "before")]
    [InlineData(" \r\n", "before")]
    public void A_text_of_the_script_shows_in_one_line_during_the_run(string text, string shown)
    {
        var live = new LiveMessage();
        Assert.Null(live.Text);
        live.Report("before");
        live.Report(text);
        Assert.Equal(shown, live.Text);
    }

    [Fact]
    public void A_long_text_shows_only_its_start()
    {
        var live = new LiveMessage();
        live.Report(new string('x', 5_000));
        Assert.Equal(new string('x', 100) + "…", live.Text);
    }

    /// <summary>"Changed database context to …" is 5701, and the texts of STATISTICS IO are 3615. They say nothing about the progress.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(50000, true)]
    [InlineData(5701, false)]
    [InlineData(3615, false)]
    public void Only_PRINT_and_RAISERROR_tell_the_progress(int number, bool shows) => Assert.Equal(shows, RunMessages.IsFromScript(number));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void An_error_of_the_script_has_the_line_in_the_editor(string? procedure)
    {
        var error = Error("SELECT 1/0", procedure, line: 2, startLine: 10, lineOffset: 100);
        Assert.Equal(("Msg 8134, Level 16, State 1, Line 112\nDivide by zero.", true), (error.Text, error.IsError));
        Assert.Equal(112, error.Error?.ScriptLine);
    }

    /// <summary>The line counts from the start of the procedure, thus it is not a line of the script.</summary>
    [Fact]
    public void An_error_in_a_procedure_names_it_and_has_no_line_in_the_editor()
    {
        var error = Error("EXEC dbo.Totals", "dbo.Totals", line: 12, startLine: 199);
        Assert.Equal("Msg 8134, Level 16, State 1, Procedure dbo.Totals, Line 12\nDivide by zero.", error.Text);
        Assert.Equal("dbo.Totals", error.Error?.Procedure);
        Assert.Null(error.Error?.ScriptLine);
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.P AS SELEC 1")]
    [InlineData("create or alter proc dbo.P as selec 1")]
    [InlineData("-- totals\nALTER  FUNCTION dbo.F() RETURNS int AS BEGIN RETURN 1/0 END")]
    [InlineData("CREATE TRIGGER t ON dbo.Orders AFTER INSERT AS SELEC 1")]
    public void A_mistake_in_the_procedure_that_the_script_creates_keeps_its_line(string sql) =>
        Assert.Equal(23, Error(sql, "P", line: 3, startLine: 20).Error?.ScriptLine);

    [Fact]
    public void An_error_without_a_line_or_a_number_opens_nothing()
    {
        var error = Error("SELECT 1", null, line: 0, startLine: 20).Error;
        Assert.Equal((0, null), (error!.Line, error.ScriptLine));
        Assert.Null(QueryRunResult.Failed("The server was not found. Line 4").Messages[0].Error);
    }

    [Fact]
    public void The_first_100_results_show()
    {
        Assert.True(RunMessages.ShowsNext(0));
        Assert.True(RunMessages.ShowsNext(99));
        Assert.False(RunMessages.ShowsNext(100));
        Assert.Equal("This run returned 300 results. LeanSQL shows the first 100.", RunMessages.MoreResults(300).Text);
    }

    [Fact]
    public void A_batch_that_go_skips_is_told_with_the_line_of_go()
    {
        var batch = BatchSplitter.Split("SELECT 1\nGO\nSELECT 2,\n  3\nGO 0")[1];
        Assert.Contains("in line 5 ", RunMessages.Skipped(batch, lineOffset: 0).Text);
        Assert.Contains("in line 15 ", RunMessages.Skipped(batch, lineOffset: 10).Text);
    }

    [Fact]
    public void A_closed_connection_tells_if_batches_did_not_run()
    {
        Assert.Contains("hadn't started", RunMessages.ConnectionClosed(notAllRan: true).Text);
        Assert.DoesNotContain("hadn't started", RunMessages.ConnectionClosed(notAllRan: false).Text);
        Assert.Null(RunMessages.ConnectionClosed(notAllRan: true).Error);
    }
}
