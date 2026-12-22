using System.Text.Json;
using LeanSQL.Builder.JsonWriter;
using LeanSQL.Views.Json;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The array levels that the OPENJSON writer reads, from the place of the selected array.</summary>
public class OpenJsonPathTests
{
    private static string[] Paths(params string?[] segments) => JsonPaths.Levels(segments).Select(l => l.Path).ToArray();

    [Fact]
    public void Each_array_on_the_way_is_a_level_and_the_index_goes() =>
        Assert.Equal(new[] { "$.orders", "$.prompts" }, Paths("orders", null, "prompts"));

    [Fact]
    public void The_root_can_be_the_array() => Assert.Equal(new[] { "$" }, Paths());

    [Fact]
    public void An_array_in_an_array_has_the_path_of_the_item() => Assert.Equal(new[] { "$.a", "$" }, Paths("a", null));

    [Fact]
    public void Odd_names_get_quotes() => Assert.Equal(new[] { "$.data.\"unit list\"" }, Paths("data", "unit list"));

    [Fact]
    public void A_name_with_a_dollar_sign_gets_quotes() => Assert.Equal(new[] { "$.\"$values\"" }, Paths("$values"));

    [Fact]
    public void Segments_of_a_node()
    {
        using var doc = JsonDocument.Parse("""{"orders":[{"prompts":[{}]}]}""");
        var prompts = JsonNode.Root(doc.RootElement, _ => { }).Children[0].Children[0].Children[0];
        Assert.Equal(new[] { "orders", null, "prompts" }, prompts.Segments);
        Assert.Equal("$.orders[0].prompts", prompts.Path);
    }
}
