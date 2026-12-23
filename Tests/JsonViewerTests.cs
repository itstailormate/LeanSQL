using System.Text.Json;
using LeanSQL.Views;
using LeanSQL.Views.Json;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The tree of the JSON viewer: SQL paths, search, JSON in strings, and the detection of JSON columns.</summary>
public class JsonViewerTests
{
    private const string Sample = """
        {"orderId":884212,"tests":[{"code":"HBA1C","price":12.5},{"code":"CRP"}],"unit price":3,"notes":"{\"source\":\"portal\"}"}
        """;

    private static JsonNode Root(string json, List<JsonDocument> keep)
    {
        var doc = JsonDocument.Parse(json);
        keep.Add(doc);
        return JsonNode.Root(doc.RootElement, keep.Add);
    }

    [Theory]
    [InlineData("""{"a":[1,2]}""", true)]
    [InlineData("""{"a":[1,2,]}""", false)]
    [InlineData("""{"a":1 /* note */}""", false)]
    public void Comments_and_trailing_commas_show_but_are_not_json_for_sql_server(string json, bool forSqlServer)
    {
        using var doc = JsonText.Parse(json, out var accepted);
        Assert.Equal(forSqlServer, accepted);
        Assert.True(doc.RootElement.TryGetProperty("a", out _));
    }

    [Fact]
    public void A_text_that_is_not_json_still_fails() => Assert.ThrowsAny<JsonException>(() => JsonText.Parse("{\"a\":", out _));

    [Fact]
    public void Paths_are_sql_json_paths()
    {
        var keep = new List<JsonDocument>();
        var root = Root(Sample, keep);
        var tests = root.Children.Single(c => c.Name == "tests");
        Assert.Equal("$.tests", tests.Path);
        Assert.Equal("$.tests[1].code", tests.Children[1].Children[0].Path);
        Assert.Equal("$.\"unit price\"", root.Children.Single(c => c.Name == "unit price").Path);
    }

    [Fact]
    public void A_long_text_shows_its_start()
    {
        var node = Root($"{{\"file\":\"{new string('A', 100_000)}\",\"short\":\"a\\\"b\"}}", new List<JsonDocument>());
        Assert.Equal("\"" + new string('A', 399) + "…", node.Children[0].ValueText);
        Assert.Equal("\"a\\\"b\"", node.Children[1].ValueText);
    }

    [Fact]
    public void Find_looks_at_keys_and_values()
    {
        var keep = new List<JsonDocument>();
        var root = Root(Sample, keep);
        Assert.Equal(new[] { "$.tests[0].code", "$.tests[1].code" }, root.Find("code").Select(n => n.Path));
        Assert.Equal("$.tests[1].code", Assert.Single(root.Find("crp")).Path);
    }

    [Fact]
    public void Json_inside_a_string_opens_as_its_own_tree()
    {
        var keep = new List<JsonDocument>();
        var notes = Root(Sample, keep).Children.Single(c => c.Name == "notes");
        Assert.True(notes.CanParseInner);
        notes.ParseInner();
        var inner = Assert.Single(notes.Children);
        Assert.True(inner.InsideString);
        Assert.Equal("portal", inner.Children[0].Element.GetString());
    }

    [Theory]
    [InlineData("{\"a\":1}", true)]
    [InlineData("  [1, 2]", true)]
    [InlineData("{not json", false)]
    [InlineData("hello", false)]
    [InlineData(null, false)]
    public void Spotting_json_values(string? value, bool expected) => Assert.Equal(expected, ResultGrid.LooksLikeJson(value));
}
