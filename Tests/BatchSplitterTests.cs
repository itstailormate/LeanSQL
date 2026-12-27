using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>GO lines: where a script splits into batches, and where GO is only a part of a text, a name or a comment.</summary>
public class BatchSplitterTests
{
    private static string[] Texts(string script) => BatchSplitter.Split(script).Select(b => b.Text.Trim()).ToArray();

    [Theory]
    [InlineData("SELECT 1\nGO\nSELECT 2")]
    [InlineData("SELECT 1\r\nGO\r\nSELECT 2")]
    [InlineData("SELECT 1\n  go  \nSELECT 2")]
    [InlineData("SELECT 1\nGO -- note\nSELECT 2")]
    [InlineData("GO\nSELECT 1\nGO\nGO\nSELECT 2\nGO")]
    public void Go_on_its_own_line_splits(string script) => Assert.Equal(new[] { "SELECT 1", "SELECT 2" }, Texts(script));

    /// <summary>A comment that ended at the first */ sent the DELETE to the server.</summary>
    [Fact]
    public void Go_in_a_nested_comment_does_not_split() =>
        Assert.Single(Texts("/* outer\n/* inner */\nGO\nDELETE FROM dbo.Orders\nGO\n*/\nSELECT 1"));

    [Fact]
    public void Go_after_a_nested_comment_splits() =>
        Assert.Equal(new[] { "/* a /* b */ c */ SELECT 1", "SELECT 2" }, Texts("/* a /* b */ c */ SELECT 1\nGO\nSELECT 2"));

    [Theory]
    [InlineData("SELECT 'a\nGO\nb'")]
    [InlineData("SELECT 'it''s\nGO\n'")]
    [InlineData("SELECT 1 AS [a\nGO\nb]")]
    [InlineData("SELECT 1 AS \"a\nGO\nb\"")]
    [InlineData("SELECT 1 AS [a]]\nGO\nb]")]
    public void Go_in_a_text_or_a_name_does_not_split(string script) => Assert.Equal(new[] { script }, Texts(script));

    /// <summary>These do not open a text, thus the GO after them still counts.</summary>
    [Theory]
    [InlineData("SELECT 1 AS [Customer's ID]")]
    [InlineData("SELECT 1 AS \"it's\"")]
    [InlineData("SELECT 1 AS [a]]'b]")]
    [InlineData("SELECT '['")]
    [InlineData("SELECT '/*'")]
    [InlineData("SELECT 1 -- it's /* only a note")]
    [InlineData("SELECT 1 /* it's [ \" */")]
    public void A_quote_in_a_name_or_a_comment_does_not_hide_go(string first) =>
        Assert.Equal(new[] { first, "SELECT 2" }, Texts($"{first}\nGO\nSELECT 2"));

    [Theory]
    [InlineData("GO", 1)]
    [InlineData("GO 5", 5)]
    [InlineData("GO 5 -- five times", 5)]
    [InlineData("GO 0", 0)]
    [InlineData("GO 99999999999", 0)]
    public void The_number_after_go(string go, int repeat) => Assert.Equal(repeat, Assert.Single(BatchSplitter.Split($"SELECT 1\n{go}")).Repeat);

    [Fact]
    public void The_start_line_of_each_batch() =>
        Assert.Equal(new[] { 0, 3, 5 }, BatchSplitter.Split("SELECT 1,\n  2\nGO\nSELECT 3\nGO 2\n\nSELECT 4").Select(b => b.StartLine));
}
