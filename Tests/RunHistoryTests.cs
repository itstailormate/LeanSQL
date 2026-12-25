using System.IO;
using System.Text;
using LeanSQL.Services;
using LeanSQL.Services.History;
using LeanSQL.Services.Plans;
using LeanSQL.Views.History;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The history of the runs: what it keeps of a run, and its file. No test uses the real file of the user.</summary>
public sealed class RunHistoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"LeanSQL-test-{Guid.NewGuid():N}");

    public RunHistoryTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly Guid Tab = Guid.NewGuid();
    private static readonly DateTime Noon = new(2026, 12, 24, 12, 0, 0);

    private static RunRecord Start(string sql = "SELECT 1", string tab = "Query 1", int second = 0) =>
        RunRecord.Start(Tab, Noon.AddSeconds(second), tab, "sqlserver01", "CORP\\anna", "SalesDb", sql);

    private static QueryRunResult Failed(string message) => QueryRunResult.Failed(message);

    private static QueryRunResult Failed(int number, int level, string text, int line, string? procedure = null)
    {
        var result = new QueryRunResult { HadErrors = true };
        result.Messages.Add(RunMessages.Error(number, level, 1, procedure, line, text, batch: null, lineOffset: 0));
        return result;
    }

    // ───────────────────────────── one run ─────────────────────────────

    [Fact]
    public void A_run_ends_completed_failed_or_cancelled()
    {
        Assert.Equal(RunOutcome.Completed, Start().End(new QueryRunResult(), TimeSpan.Zero, 0).Outcome);
        Assert.Equal(RunOutcome.Failed, Start().End(Failed("x"), TimeSpan.Zero, 0).Outcome);
        Assert.Equal(RunOutcome.Cancelled, Start().End(QueryRunResult.CancelledBeforeStart(), TimeSpan.Zero, 0).Outcome);
        Assert.Equal(RunOutcome.Running, Start().Outcome);
        Assert.Equal(RunOutcome.Cancelled, Start().Stop(TimeSpan.Zero, 5).Outcome); // the tab closed before the end
    }

    [Fact]
    public void Only_a_failed_run_has_an_error()
    {
        Assert.Equal("The server was not found.", Start().End(Failed("The server was not found."), TimeSpan.Zero, 0).Error);
        Assert.Null(Start().End(QueryRunResult.CancelledBeforeStart(), TimeSpan.Zero, 0).Error);
    }

    [Fact]
    public void The_error_of_a_selection_has_the_line_in_the_selection() =>
        Assert.Equal("Msg 207, Level 16, State 1, Line 2\nInvalid column name 'x'.",
            Start().End(Failed(207, 16, "Invalid column name 'x'.", line: 12), TimeSpan.Zero, lineOffset: 10).Error);

    /// <summary>The line is a line of the procedure, thus the selection does not change it.</summary>
    [Fact]
    public void An_error_in_a_procedure_keeps_its_line()
    {
        var failed = Failed(8134, 16, "Divide by zero.", line: 12, procedure: "dbo.Totals");
        Assert.Equal("Msg 8134, Level 16, State 1, Procedure dbo.Totals, Line 12\nDivide by zero.",
            Start().End(failed, TimeSpan.Zero, lineOffset: 10).Error);
        Assert.Equal("Msg 8134, Level 16, State 1, Procedure dbo.Totals, Line 12",
            Start("EXEC dbo.Totals; CREATE LOGIN x WITH PASSWORD = 'abc'").End(failed, TimeSpan.Zero, 10).Error);
    }

    [Fact]
    public void SQL_with_a_password_is_not_in_the_run_and_not_in_its_error()
    {
        var run = Start("CREATE LOGIN x WITH PASSWORD 'abc'")
            .End(Failed(102, 15, "Incorrect syntax near 'abc'.", line: 1), TimeSpan.Zero, 0);
        Assert.Null(run.Sql);
        Assert.Equal("CREATE LOGIN … WITH PASSWORD", run.Secret);
        Assert.Equal("Msg 102, Level 15, State 1, Line 1", run.Error);
        Assert.DoesNotContain("abc", run.ToString());
    }

    /// <summary>The text can come from Windows or the network, and it has no numbers. The history cannot know what is in it.</summary>
    [Fact]
    public void An_error_without_numbers_is_not_kept_for_SQL_with_a_password()
    {
        const string secret = "CREATE LOGIN x WITH PASSWORD 'abc'";
        Assert.Null(Start(secret).End(Failed("near 'abc'"), TimeSpan.Zero, 0).Error);
        Assert.Null(Start(secret).End(Failed("Msg 102, Level 15, State 1, Line 1\nnear 'abc'"), TimeSpan.Zero, 0).Error);
    }

    [Fact]
    public void Very_long_SQL_is_not_in_the_run()
    {
        Assert.NotNull(Start(new string('x', RunRecord.MaxSqlLength)).Sql);
        var run = Start(new string('x', RunRecord.MaxSqlLength + 1));
        Assert.Null(run.Sql);
        Assert.Null(run.Secret);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("orders", true)]
    [InlineData("SALESDB orders", true)]
    [InlineData("orders master", false)]
    public void The_filter_looks_for_each_word(string filter, bool matches) =>
        Assert.Equal(matches, Start("SELECT * FROM dbo.Orders").Matches(filter));

    [Theory]
    [InlineData(RunMode.Normal, true)]
    [InlineData(RunMode.Analyzer, true)]
    [InlineData(RunMode.Detailed, true)]
    [InlineData(RunMode.EstimatedPlan, false)]
    [InlineData(RunMode.Preview, false)]
    public void Previews_and_estimates_are_not_in_the_history(RunMode mode, bool kept) => Assert.Equal(kept, mode.GoesToHistory());

    // ───────────────────────────── the file ─────────────────────────────

    private int _limit = 10;
    private string FilePath => Path.Combine(_folder, RunHistory.FileName);
    private RunHistory NewHistory() => new(new(RunHistory.FileName, _folder), () => _limit);

    [Fact]
    public void The_newest_run_is_first_and_the_oldest_goes_away()
    {
        var history = NewHistory();
        for (var i = 1; i <= 12; i++) history.End(Start($"SELECT {i}", second: i));

        var runs = NewHistory().Read().Runs; // a new start of the app reads the same runs
        Assert.Equal(10, runs.Count);
        Assert.Equal("SELECT 12", runs[0].Sql);
        Assert.Equal("SELECT 3", runs[^1].Sql);
    }

    [Fact]
    public void A_run_in_progress_is_first_and_not_in_the_file()
    {
        var history = NewHistory();
        history.End(Start("SELECT 1", second: 1).End(new QueryRunResult(), TimeSpan.Zero, 0));
        var slow = Start("SELECT 2", second: 2);
        history.Start(slow);
        Assert.Equal(new[] { "SELECT 2", "SELECT 1" }, history.Read().Runs.Select(r => r.Sql));
        Assert.Equal("SELECT 1", Assert.Single(NewHistory().Read().Runs).Sql);

        history.End(slow.End(new QueryRunResult(), TimeSpan.FromSeconds(5), 0));
        Assert.Equal(2, history.Read().Runs.Count); // the run has one row, not two
        Assert.DoesNotContain(history.Read().Runs, r => r.Outcome == RunOutcome.Running);
        Assert.Equal(2, NewHistory().Read().Runs.Count);
    }

    [Fact]
    public void Two_tabs_can_run_at_the_same_time()
    {
        var history = NewHistory();
        var other = Start() with { TabId = Guid.NewGuid() };
        history.Start(Start());
        history.Start(other);
        history.End(Start().Stop(TimeSpan.Zero, null));
        Assert.Equal(other, Assert.Single(history.Read().Runs, r => r.Outcome == RunOutcome.Running));
    }

    [Fact]
    public void The_same_run_comes_back_from_the_file()
    {
        var run = Start("SELECT N'ő'") with { Outcome = RunOutcome.Failed, Rows = 5, Elapsed = TimeSpan.FromSeconds(1.5), Error = "x" };
        NewHistory().End(run);
        Assert.Equal(run, Assert.Single(NewHistory().Read().Runs));
    }

    [Fact]
    public void The_file_is_encrypted()
    {
        NewHistory().End(Start("SELECT * FROM dbo.Orders"));
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(FilePath));
        Assert.DoesNotContain("Orders", text);
        Assert.DoesNotContain("sqlserver01", text);
    }

    [Fact]
    public void After_a_damaged_file_the_history_starts_empty()
    {
        File.WriteAllBytes(FilePath, new byte[] { 1, 2, 3 });
        var (runs, problem) = NewHistory().Read();
        Assert.Empty(runs);
        Assert.Null(problem);
        NewHistory().End(Start());
        Assert.Single(NewHistory().Read().Runs);
    }

    [Fact]
    public void A_locked_file_does_not_disturb_a_run_and_keeps_its_runs()
    {
        var history = NewHistory();
        history.End(Start("SELECT 1"));
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            history.End(Start("SELECT 2"));
            Assert.StartsWith("Couldn't read the history: ", history.Read().Problem);
            history.Start(Start("SELECT 3"));
            Assert.Equal("SELECT 3", Assert.Single(history.Read().Runs).Sql); // the runs in progress still show
            Assert.Throws<IOException>(history.Clear);
        }
        Assert.Equal("SELECT 1", Assert.Single(NewHistory().Read().Runs).Sql);
    }

    [Fact]
    public void A_failed_save_shows_its_reason_until_the_next_save()
    {
        var inTheWay = Directory.CreateDirectory(FilePath + ".tmp"); // the app can read the file, but the write fails
        var history = NewHistory();
        history.End(Start());
        Assert.StartsWith("The last run wasn't saved: ", history.Read().Problem);
        inTheWay.Delete();
        history.End(Start());
        Assert.Null(history.Read().Problem);
    }

    // ───────────────────────────── the settings ─────────────────────────────

    [Theory]
    [InlineData(0, 1)]
    [InlineData(10, 10)]
    [InlineData(1000, 25)]
    public void The_number_of_runs_has_limits(int value, int saved) => Assert.Equal(saved, new AppSettings { HistoryRuns = value }.HistoryRuns);

    [Fact]
    public void The_history_is_on_with_10_runs_by_default() =>
        Assert.Equal((true, 10), (new AppSettings().KeepHistory, new AppSettings().HistoryRuns));

    [Fact]
    public void A_lower_number_removes_the_oldest_runs_immediately()
    {
        var history = NewHistory();
        for (var i = 1; i <= 5; i++) history.End(Start($"SELECT {i}", second: i));
        _limit = 2;
        history.ApplySettings();
        Assert.Equal(new[] { "SELECT 5", "SELECT 4" }, NewHistory().Read().Runs.Select(r => r.Sql));
    }

    [Fact]
    public void Switched_off_it_gets_no_new_runs_and_keeps_the_saved_runs()
    {
        var history = NewHistory();
        history.End(Start("SELECT 1", second: 1));
        history.Start(Start("SELECT 2", second: 2));
        _limit = 0;
        history.ApplySettings();
        Assert.Equal("SELECT 1", Assert.Single(history.Read().Runs).Sql); // the run in progress does not show
        history.End(Start("SELECT 2", second: 2));
        Assert.Equal("SELECT 1", Assert.Single(history.Read().Runs).Sql);
    }

    [Fact]
    public void Clear_deletes_the_file_but_not_a_run_in_progress()
    {
        var history = NewHistory();
        history.End(Start("SELECT 1", second: 1));
        history.Start(Start("SELECT 2", second: 2));
        history.Clear();
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Equal("SELECT 2", Assert.Single(history.Read().Runs).Sql);
    }

    // ───────────────────────────── the way back to the tab ─────────────────────────────

    [Theory]
    [InlineData("SELECT 1", "SELECT 1", 0)]
    [InlineData("\r\nSELECT 1\r\n", "SELECT 1", 2)]
    [InlineData("SELECT 1;\nSELECT 2;", "SELECT 2;", 10)]
    [InlineData("SELECT 1;\nSELECT 2;", "\nSELECT 2;\n", 10)] // the selection had more spaces
    [InlineData("SELECT 10; SELECT 1;", "SELECT 1", 11)] // not in SELECT 10
    [InlineData("SELECT 1\nGO\nSELECT 2", "SELECT 1", 0)]
    [InlineData("SELECT 1 -- done", "SELECT 1", 0)]
    [InlineData("SELECT 10", "SELECT 1", null)]
    [InlineData("SELECT 2", "SELECT 1", null)]
    [InlineData("", "SELECT 1", null)]
    public void The_SQL_of_a_run_is_found_in_its_tab(string text, string sql, int? place) =>
        Assert.Equal(place, SqlPlace.Find(text, sql, "")?.Start);

    /// <summary>If the app selected only the old part, F5 would delete all rows.</summary>
    [Theory]
    [InlineData("DELETE FROM dbo.Orders WHERE Id = 5")]
    [InlineData("DELETE FROM dbo.Orders\r\nWHERE Id = 5;")]
    [InlineData("DELETE FROM dbo.Orders -- not all\nWHERE Id = 5")]
    [InlineData("-- DELETE FROM dbo.Orders")]
    [InlineData("/* DELETE FROM dbo.Orders */ SELECT 1")]
    [InlineData("SELECT 'DELETE FROM dbo.Orders'")]
    [InlineData("DELETE FROM dbo.Orders WHERE Name = 'open quote")]
    public void SQL_that_got_a_new_end_is_a_different_statement(string text) => Assert.Null(SqlPlace.Find(text, "DELETE FROM dbo.Orders", ""));

    [Fact]
    public void A_selection_is_found_if_the_same_word_still_follows_it()
    {
        const string text = "SELECT * FROM (SELECT Id FROM dbo.Orders) AS o";
        const string part = "SELECT Id FROM dbo.Orders";
        var next = SqlPlace.NextWord(text, text.IndexOf(part, StringComparison.Ordinal) + part.Length);
        Assert.Equal(")", next);
        Assert.Equal(15, SqlPlace.Find(text, part, next)?.Start);
        Assert.Null(SqlPlace.Find(text.Replace(")", " WHERE Id = 5)"), part, next));
    }

    // ───────────────────────────── the table ─────────────────────────────

    [Fact]
    public void A_run_in_progress_shows_the_time_since_its_start()
    {
        var row = new HistoryRow(Start(), Noon.AddSeconds(3));
        Assert.Equal(("Running", "3.0 s"), (row.Result, row.Duration));
        row.Tick(Noon.AddSeconds(4));
        Assert.Equal("4.0 s", row.Duration);

        var ended = new HistoryRow(Start().Stop(TimeSpan.FromSeconds(2), null), Noon.AddSeconds(3));
        ended.Tick(Noon.AddSeconds(4));
        Assert.Equal(("Cancelled", "2.0 s"), (ended.Result, ended.Duration));
    }

    [Fact]
    public void The_table_shows_the_SQL_in_one_line() => Assert.Equal("SELECT 1 FROM x", HistoryRow.OneLine("SELECT 1\r\n\tFROM  x\n"));

    [Theory]
    [InlineData(0.84, "0.8 s")]
    [InlineData(72, "1:12 min")]
    [InlineData(3725, "1:02:05 h")]
    public void The_table_shows_a_short_duration(double seconds, string text) =>
        Assert.Equal(text, HistoryRow.DurationText(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void The_table_shows_the_day_only_if_it_is_not_today()
    {
        Assert.Equal("Today 12:00:00", HistoryRow.StartText(Noon, Noon.AddHours(2)));
        Assert.Equal("Dec 24 12:00:00", HistoryRow.StartText(Noon, Noon.AddDays(1)));
        Assert.Equal("2026 Dec 24 12:00:00", HistoryRow.StartText(Noon, Noon.AddDays(30)));
    }
}
