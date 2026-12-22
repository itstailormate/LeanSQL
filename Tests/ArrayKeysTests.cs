using LeanSQL.Builder.JsonWriter;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The keys that the OPENJSON writer finds in the rows of a result.</summary>
public class ArrayKeysTests
{
    private static readonly string?[] Root = Array.Empty<string?>();
    private static readonly string?[] Prompts = { "orders", null, "prompts" };

    private static ArrayKeys Read(string?[] segments, params string?[] texts) => ArrayKeys.Read(texts, JsonPaths.Levels(segments));

    private static string[] Paths(LevelKeys level) => level.Keys.Select(k => k.Path).ToArray();

    [Fact]
    public void Nested_objects_unpack()
    {
        var level = Assert.Single(Read(Root,
            """[{"question":{"code":"Q4"},"answer":{"logical":true}},{"question":{"code":"Q7"},"answer":{"text":"x"}}]""").Levels);
        Assert.Equal(new[] { "$.question.code", "$.answer.logical", "$.answer.text" }, Paths(level));
        Assert.Equal(new[] { 2, 1, 1 }, level.Keys.Select(k => k.Found));
        Assert.All(level.Keys, k => Assert.Equal(2, k.Items));
    }

    [Fact]
    public void Every_index_of_the_outer_level_counts()
    {
        var keys = Read(Prompts, """{"orders":[{"prompts":[{"a":1}]},{"prompts":[{"a":2},{"a":3}]}]}""");
        Assert.Equal(3, Assert.Single(keys.Levels[1].Keys).Items);
    }

    [Fact]
    public void Outer_level_leaves_out_the_array_it_leads_to()
    {
        var keys = Read(Prompts, """{"orders":[{"number":"A","prompts":[{"a":1}]}]}""");
        Assert.Equal(new[] { "$.number" }, Paths(keys.Levels[0]));
        Assert.Equal(new[] { "$.a" }, Paths(keys.Levels[1]));
    }

    [Fact]
    public void An_array_in_an_array_has_no_key_for_the_outer_level()
    {
        var keys = Read(new[] { "a", null }, """{"a":[[{"x":1}],[{"x":2}]]}""");
        Assert.Empty(keys.Levels[0].Keys);
        Assert.Equal(2, Assert.Single(keys.Levels[1].Keys).Items);
    }

    [Fact]
    public void Keys_come_from_all_rows() =>
        Assert.Equal(new[] { "$.a", "$.b" }, Paths(Read(Root, """[{"a":1}]""", """[{"b":1}]""").Levels[0]));

    [Fact]
    public void Case_matters() => Assert.Equal(new[] { "$.id", "$.ID" }, Paths(Read(Root, """[{"id":1,"ID":2}]""").Levels[0]));

    [Fact]
    public void Plain_values_have_one_key()
    {
        var key = Assert.Single(Read(Root, "[1, 2]").Levels[0].Keys);
        Assert.Equal("$", key.Path);
        Assert.Equal(2, key.Values.Count);
    }

    [Fact]
    public void An_object_in_place_of_the_array_is_one_item() =>
        Assert.Equal(1, Assert.Single(Read(new[] { "tests" }, """{"tests":{"a":1}}""").Levels[0].Keys).Items);

    [Fact]
    public void Bad_and_empty_text_is_flagged_and_skipped()
    {
        var keys = Read(Root, "{ not json", "", null, """[{"a":1}]""");
        Assert.True(keys.HasBadJson);
        Assert.Equal(new[] { "$.a" }, Paths(keys.Levels[0]));
        Assert.False(Read(Root, null, """[{"a":1}]""").HasBadJson);
    }

    [Fact]
    public void A_text_that_is_only_a_number_is_not_json_for_openjson() => Assert.True(Read(Root, "12").HasBadJson);

    [Fact]
    public void A_null_value_counts_as_missing()
    {
        var key = Assert.Single(Read(Root, """[{"a":null},{"a":1}]""").Levels[0].Keys);
        Assert.Equal((1, 2), (key.Found, key.Items));
    }

    [Fact]
    public void Nested_list_is_json() => Assert.True(Assert.Single(Read(Root, """[{"attachments":[1]}]""").Levels[0].Keys).IsJson);
}
