using System.IO;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The text of a result for the clipboard, its CSV, and the rows that a copy or an export of the full result takes.</summary>
public class ResultTextTests
{
    private static ResultSet Result(string[] columns, params string?[][] rows)
    {
        var rs = new ResultSet { Columns = columns };
        foreach (var row in rows) rs.Add(row, 100);
        rs.Complete();
        rs.Publish(int.MaxValue);
        return rs;
    }

    private static string Copy(ResultSet rs, bool headers = false) =>
        ResultText.ToTsv(rs, rs.AllRows(), Enumerable.Range(0, rs.Columns.Length).ToList(), headers);

    [Theory]
    [InlineData("a\tb", "\"a\tb\"")]
    [InlineData("first\r\nsecond", "\"first\r\nsecond\"")]
    [InlineData("first\nsecond", "\"first\nsecond\"")]
    [InlineData("first\rsecond", "\"first\rsecond\"")]
    [InlineData("\"quoted\" text", "\"\"\"quoted\"\" text\"")]
    [InlineData("say \"hi\"\tnow", "\"say \"\"hi\"\"\tnow\"")]
    public void A_value_that_Excel_would_split_goes_in_quotes(string value, string expected) =>
        Assert.Equal($"{expected}\t1\r\n", Copy(Result(["note", "n"], [value, "1"])));

    [Theory]
    [InlineData("normal")]
    [InlineData("")]
    [InlineData("a,b;c")]
    [InlineData("say \"hi\"")]
    [InlineData(" \"after a space\"")]
    public void Other_values_stay_as_they_are(string value) =>
        Assert.Equal($"{value}\tNULL\r\n", Copy(Result(["note", "n"], [value, null])));

    [Theory]
    [InlineData(0, "0 rows")]
    [InlineData(1, "1 row")]
    [InlineData(2, "2 rows")]
    public void One_row_is_not_rows(long count, string text) => Assert.Equal(text, ResultText.RowCount(count));

    [Fact]
    public void Csv_puts_commas_quotes_and_line_breaks_in_quotes()
    {
        using var w = new StringWriter { NewLine = "\n" };
        ResultText.WriteCsv(w, ["a,b", "c"], [new string?[] { "x\"y", "line1\nline2" }, new string?[] { null, "plain" }], ',');
        Assert.Equal("\"a,b\",c\n\"x\"\"y\",\"line1\nline2\"\n,plain\n", w.ToString());
    }

    [Theory]
    [InlineData(',', "a;b,\"c,d\",e\tf\n")]
    [InlineData(';', "\"a;b\";c,d;e\tf\n")]
    [InlineData('\t', "a;b\tc,d\t\"e\tf\"\n")]
    public void Csv_puts_a_value_with_the_separator_in_quotes(char separator, string line)
    {
        using var w = new StringWriter { NewLine = "\n" };
        ResultText.WriteCsv(w, ["a;b", "c,d", "e\tf"], [], separator);
        Assert.Equal(line, w.ToString());
    }

    [Fact]
    public void A_column_name_with_a_tab_goes_in_quotes() =>
        Assert.Equal("\"a\tb\"\tn\r\nx\t1\r\n", Copy(Result(["a\tb", "n"], ["x", "1"]), headers: true));

    /// <summary>The rows go into the grid on a timer. A copy or an export can start before its last tick.</summary>
    [Fact]
    public void All_rows_include_those_that_waited_for_the_grid()
    {
        var rs = new ResultSet { Columns = ["n"] };
        foreach (var n in new[] { "1", "2", "3" }) rs.Add([n], 100);
        rs.Complete();
        rs.Publish(1);
        rs.Publish(int.MaxValue);
        Assert.Equal(["1", "2", "3"], rs.AllRows().Select(r => r[0]));
    }

    /// <summary>The search for JSON runs one time. It must not run while the rows of a fast query still wait.</summary>
    [Fact]
    public void A_complete_result_shows_all_its_rows_only_after_the_last_one_moved()
    {
        var rs = new ResultSet { Columns = ["n"] };
        Assert.False(rs.AllRowsShown);
        rs.Add(["1"], 1);
        rs.Add(["2"], 1); // after the limit: on the disk, never in the grid
        rs.Complete();
        Assert.False(rs.AllRowsShown);
        rs.Publish(int.MaxValue);
        Assert.True(rs.AllRowsShown);
        rs.Dispose();
    }

    /// <summary>The query goes on, but the rows after the limit no longer go to the disk.</summary>
    [Theory]
    [InlineData(SpaceCheck.Minimum - 1, true)]
    [InlineData(SpaceCheck.Minimum, false)]
    public void A_large_result_does_not_fill_the_disk(long free, bool stops)
    {
        using var rs = new ResultSet { Columns = ["n"], Space = new SpaceCheck(() => free, every: 1_000) };
        foreach (var n in Enumerable.Range(0, 10)) rs.Add([n + new string('x', 399)], 1);
        rs.Complete();
        rs.Publish(int.MaxValue);
        Assert.Equal((stops, 10L), (rs.OverflowFailed, rs.TotalRows));
        Assert.Equal(stops ? "0123" : "0123456789", string.Concat(rs.AllRows().Select(r => r[0]![0]))); // 3 rows of 400 bytes are more than 1,000
    }

    [Fact]
    public void The_free_space_counts_only_after_each_64_MB()
    {
        var looks = 0;
        var check = new SpaceCheck(() => { looks++; return SpaceCheck.Minimum; });
        const long mb = 1 << 20;
        foreach (var written in new[] { 0, 63 * mb, 64 * mb, 65 * mb, 127 * mb, 128 * mb }) Assert.False(check.IsLow(written));
        Assert.Equal(2, looks);
    }

    [Fact]
    public void A_complete_result_needs_no_question() =>
        Assert.Null(ResultText.IncompleteQuestion(stopped: false, diskFull: false, "Export"));

    [Theory]
    [InlineData(true, false, "Export", "The query stopped before the last row. Export the rows that arrived?")]
    [InlineData(true, false, "Copy", "The query stopped before the last row. Copy the rows that arrived?")]
    [InlineData(false, true, "Export", "The disk was full or almost full, so some rows are missing. Export the others?")]
    [InlineData(true, true, "Export", "The disk was full or almost full, so some rows are missing. Export the others?")]
    public void An_incomplete_result_asks_and_says_why(bool stopped, bool diskFull, string action, string expected) =>
        Assert.Equal(expected, ResultText.IncompleteQuestion(stopped, diskFull, action));
}
