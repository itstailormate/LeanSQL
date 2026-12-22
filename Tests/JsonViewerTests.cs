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
