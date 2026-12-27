using System.Text.Json;
using LeanSQL.Builder.JsonWriter;
using LeanSQL.Views;
using LeanSQL.Views.Json;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The tree of the JSON viewer: SQL paths, search, JSON in strings, and the detection of JSON columns.</summary>
public class JsonViewerTests
{
    private const string Sample = """
        {"orderId":100200,"items":[{"code":"A-100","price":12.5},{"code":"B-200"}],"unit price":3,"notes":"{\"source\":\"portal\"}"}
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

    /// <summary>JavaScript writes half an emoji as an escape, for example after it cut a text. SQL Server accepts such JSON.</summary>
    [Theory]
    [InlineData("""{"a":"ok \ud83d"}""", "ok \ufffd")]
    [InlineData("""{"a":"\uDE00 ok"}""", "\ufffd ok")]
    [InlineData("""{"a":"\ud83d\ud83d\ude00"}""", "\ufffd\ud83d\ude00")]
    [InlineData("""{"a":"C:\\ud83d"}""", "C:\\ud83d")]
    [InlineData("""{"a":"\ud83d\ude00"}""", "\ud83d\ude00")]
    public void Half_an_emoji_in_json_shows_as_an_unknown_character(string json, string value)
    {
        using var doc = JsonText.Parse(json, out var forSqlServer);
        Assert.True(forSqlServer);
        Assert.Equal(value, doc.RootElement.GetProperty("a").GetString());
        Assert.True(ResultGrid.LooksLikeJson(json));
    }

    [Fact]
    public void Half_an_emoji_in_a_key_or_in_inner_json_does_not_stop_the_viewer()
    {
        using var doc = JsonText.Parse("""{"k\ud83d":"{\"b\":\"\\ud83d\"}"}""", out _);
        var root = JsonNode.Root(doc.RootElement, _ => { });
        var inner = root.Children.Single();
        inner.ParseInner();
        Assert.Equal("k\ufffd", inner.Name);
        Assert.Equal("\"\ufffd\"", inner.Children[0].Children[0].ValueText);
        Assert.Contains("k", root.ToJson(indented: true));
        Assert.Equal(2, root.Find("\ufffd").Count());
    }

    [Fact]
    public void A_text_that_is_not_json_still_fails() => Assert.ThrowsAny<JsonException>(() => JsonText.Parse("{\"a\":", out _));

    [Fact]
    public void Paths_are_sql_json_paths()
    {
        var keep = new List<JsonDocument>();
        var root = Root(Sample, keep);
        var items = root.Children.Single(c => c.Name == "items");
        Assert.Equal("$.items", items.Path);
        Assert.Equal("$.items[1].code", items.Children[1].Children[0].Path);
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
        Assert.Equal(new[] { "$.items[0].code", "$.items[1].code" }, root.Find("code").Select(n => n.Path));
        Assert.Equal("$.items[1].code", Assert.Single(root.Find("b-200")).Path);
    }

    [Fact]
    public void Find_looks_at_all_of_a_long_text()
    {
        var root = Root($"{{\"file\":\"{new string('A', 5_000)} needle \\\"quoted\\\"\"}}", new List<JsonDocument>());
        Assert.Equal("$.file", Assert.Single(root.Find("Needle")).Path);
        Assert.Single(root.Find("\"quoted\""));
        Assert.Empty(root.Find("missing"));
    }

    /// <summary>The parser counts bytes, and an accented letter has two or more.</summary>
    [Theory]
    [InlineData("{\"a\": x}", 1, 7, 6)]
    [InlineData("{\"árvíztűrő\": x}", 1, 15, 14)]
    [InlineData("{\r\n\"ő\": \"😀\" x}", 2, 11, 13)]
    [InlineData("{\"ő\":", 1, 6, 5)]
    public void The_place_of_an_error_counts_characters(string text, int line, int column, int offset)
    {
        var error = Assert.ThrowsAny<JsonException>(() => JsonText.Parse(text, out _));
        Assert.Equal((line, column, offset), JsonText.PlaceOf(text, error));
    }

    [Theory]
    [InlineData("Payload", "$.a", false, "JSON_VALUE(Payload, '$.a')")]
    [InlineData("My data", "$.it's", true, "JSON_QUERY([My data], '$.it''s')")]
    [InlineData("Payload", "$.\"ő\"", false, "JSON_VALUE(Payload, N'$.\"ő\"')")] // without the N, the server reads an o
    public void The_SQL_that_reads_a_value(string column, string path, bool isContainer, string sql) =>
        Assert.Equal(sql, JsonSql.Read(column, path, isContainer));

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
