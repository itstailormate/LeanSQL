using LeanSQL.Builder;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The layout line keeps the positions of the boxes of each block.</summary>
public class CanvasLayoutTests
{
    private static readonly ImportCheck Check = new(new Dictionary<string, IReadOnlyList<BuilderColumn>>
    {
        ["dbo.Orders"] = new[] { new BuilderColumn { Name = "Id", Type = "int" } }
    });

    [Theory]
    [InlineData("q", "q")]
    [InlineData("q", "Q")] // the names in the line are not case-sensitive
    public async Task Two_subselects_with_the_same_name_keep_their_own_positions(string first, string second)
    {
        var (made, _) = await Check.Import(
            $"SELECT {first}.Id FROM (SELECT o.Id FROM dbo.Orders o) AS {first} UNION ALL SELECT {second}.Id FROM (SELECT o.Id FROM dbo.Orders o) AS {second}");
        Subselects(made.Query)[0].Tables[0].X = 111;
        Subselects(made.Query)[1].Tables[0].X = 222;

        var (opened, _) = await Check.Import(SqlGenerator.Generate(made.Query, signed: true, layout: true));
        Assert.Equal(new[] { 111.0, 222.0 }, Subselects(opened.Query).Select(b => b.Tables[0].X));
    }

    [Fact]
    public void A_subselect_with_a_unique_name_has_the_key_of_older_versions()
    {
        var layout = CanvasLayout.Read("-- LeanSQL layout: {\"sub:q\":{\"o\":[5,6,1]}}");
        Assert.Equal(new[] { 5, 6, 1 }, layout!["SUB:q"]["O"]);
    }

    [Fact]
    public void A_line_with_the_same_key_two_times_is_damaged() =>
        Assert.Null(CanvasLayout.Read("-- LeanSQL layout: {\"sub:q\":{},\"sub:Q\":{}}"));

    private static List<QueryBlock> Subselects(Query q) => q.AllBlocks().Where(b => b.Role == BlockRole.Subquery).ToList();
}
