using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The rows that the OPENJSON writer reads its keys from.</summary>
public class JsonSampleTests
{
    private static ResultSet Result(params string?[] values)
    {
        var rs = new ResultSet { Columns = new[] { "Payload" } };
        foreach (var value in values) rs.Add(new[] { value }, keepInMemory: 1_000);
        rs.Complete();
        rs.Publish(int.MaxValue);
        return rs;
    }

    [Fact]
    public void Clicked_row_comes_first()
    {
        using var rs = Result(Enumerable.Range(0, 300).Select(i => i.ToString()).ToArray());
        var texts = JsonSample.Take(rs, 0, clickedRow: 250);
        Assert.Equal(JsonSample.MaxRows, texts.Count);
        Assert.Equal("250", texts[0]);
        Assert.Equal("0", texts[1]);
        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Fact]
    public void Long_values_are_complete()
    {
        var value = new string('x', ResultSet.PreviewChars * 3);
        using var rs = Result(value);
        Assert.Equal(value, Assert.Single(JsonSample.Take(rs, 0, 0)));
    }

    [Fact]
    public void Stops_at_the_character_limit()
    {
        using var rs = Result("aaaa", "bbbb", null, "cccccccccc");
        Assert.Equal(new[] { "aaaa", "bbbb", null }, JsonSample.Take(rs, 0, 0, maxChars: 8));
        Assert.Equal(new[] { "cccccccccc" }, JsonSample.Take(rs, 0, 3, maxChars: 8));
    }

    [Fact]
    public void Sample_is_a_copy()
    {
        var value = new string('x', ResultSet.PreviewChars + 1);
        var rs = Result(value);
        var texts = JsonSample.Take(rs, 0, 0);
        rs.Dispose();
        Assert.Equal(value, texts[0]);
    }
}
