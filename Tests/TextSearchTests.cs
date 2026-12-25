using LeanSQL.Views.Editing;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The matches of the find bar, in the full script and in a selection.</summary>
public class TextSearchTests
{
    private const string Script = "one sample\ntwo Sample\nthree sample"; // the matches start at 4, 15 and 28

    [Theory]
    [InlineData(0, 34, new[] { 4, 15, 28 })]
    [InlineData(0, 22, new[] { 4, 15 })]
    [InlineData(5, 34, new[] { 15, 28 })] // the first match starts before the selection
    [InlineData(0, 20, new[] { 4 })]      // the second match goes across the end
    [InlineData(4, 10, new[] { 4 })]      // the selection is the match
    [InlineData(11, 14, new int[0])]
    public void Only_a_full_match_in_the_range_counts(int start, int end, int[] expected)
    {
        Assert.Equal(expected, TextSearch.Find(Script, "sample", matchCase: false, start, end));
    }

    [Fact]
    public void Match_case() => Assert.Equal(new[] { 4, 28 }, TextSearch.Find(Script, "sample", matchCase: true, 0, Script.Length));

    [Fact]
    public void Matches_do_not_overlap() => Assert.Equal(new[] { 1, 3 }, TextSearch.Find("aaaaaa", "aa", matchCase: true, 1, 6));
}
