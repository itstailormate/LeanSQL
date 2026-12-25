using System.Text.Json;
using LeanSQL.Builder.JsonWriter;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>What the two kinds of the JSON writer have in common, and the texts of the OPENJSON kind.</summary>
public class JsonQueryTests
{
    private static KeySample Key(string json, params string[] members)
    {
        using var doc = JsonDocument.Parse(json);
        return new KeySample(members, new[] { doc.RootElement.Clone() }, 1);
    }

    private static OpenJsonQuery Prompts(string json) =>
        OpenJsonQuery.Create(SourceQuery.For("SELECT Payload FROM dbo.Requests", 0, new[] { "Payload" }), 0,
            ArrayKeys.Read(new[] { json }, JsonPaths.Levels(new[] { "orders", null, "prompts" })), KeyPick.Below());

    /// <summary>The paths that start selected. Nested lists are the keys that hold JSON.</summary>
    private static string[] Taken(KeyPick pick, params KeySample[] keys) => pick.From(keys, k => k.IsJson).Select(k => k.Path).ToArray();

    [Fact]
    public void Pick_exact_path_only() =>
        Assert.Equal(new[] { "$.a" }, Taken(new KeyPick(new[] { "$.a" }), Key("1", "a"), Key("1", "a", "b"), Key("1", "ab")));

    [Fact]
    public void Pick_with_nested_takes_the_fields_below() =>
        Assert.Equal(new[] { "$.a", "$.a.b", "$.a.\"odd name\"" },
            Taken(KeyPick.Below("a"), Key("1", "a"), Key("1", "a", "b"), Key("1", "a", "odd name"), Key("1", "ab"), Key("[1]", "a", "list")));

    [Fact]
    public void Pick_of_a_list_itself_takes_it() =>
        Assert.Equal(new[] { "$.files", "$.files.count" }, Taken(KeyPick.Below("files"), Key("[1]", "files"), Key("1", "files", "count")));

    [Fact]
    public void Pick_without_members_takes_all_keys_but_not_the_lists() =>
        Assert.Equal(new[] { "$.a", "$.b.c" }, Taken(KeyPick.Below(), Key("1", "a"), Key("1", "b", "c"), Key("[1]", "d")));

    [Fact]
    public void Pick_takes_the_nested_lists_only_if_there_is_nothing_else()
    {
        KeySample list = Key("[1]", "a", "list"), text = Key("1", "a", "text"), other = Key("[1]", "b");
        Assert.Equal(new[] { "$.a.text" }, Taken(KeyPick.Below("a"), list, text, other));
        Assert.Equal(new[] { "$.a.list" }, Taken(KeyPick.Below("a"), list, other));
    }

    [Fact]
    public void Option_of_a_list_query()
    {
        var q = Prompts("""{"orders":[{"prompts":[{"a":1}]}]}""");
        Assert.Equal(("Rows without items", "Drop them · CROSS APPLY", "Keep them · OUTER APPLY"), (q.Option.Heading, q.Option.Off, q.Option.On));
        Assert.Contains("CROSS APPLY", q.Write());
        q.Option.IsOn = true;
        Assert.Contains("OUTER APPLY", q.Write());
        Assert.DoesNotContain("CROSS APPLY", q.Write());
    }

    [Fact]
    public void Lists_show_the_selected_array_first()
    {
        var both = Prompts("""{"orders":[{"number":"A","prompts":[{"a":1}]}]}""");
        Assert.Equal(new[] { "Columns from each item of prompts", "Columns from orders (outer level)" }, both.Lists.Select(l => l.Heading));
        Assert.Single(Prompts("""{"orders":[{"prompts":[{"a":1}]}]}""").Lists); // orders has no other keys
    }

    [Fact]
    public void Title_and_notes_of_a_list_query()
    {
        var q = Prompts("""{"orders":[{"prompts":[{"a":1}]}]}""");
        Assert.Equal("Read Payload → orders → prompts as rows — LeanSQL", q.Title("Payload"));
        Assert.Equal(new[]
        {
            "In a column that isn't text, an empty text becomes NULL, and extra decimals are rounded.",
            "In a text column, a shorter type cuts the text.",
            "Keys and types come from 1 row. Check a type if other rows hold longer or different values."
        }, q.Notes);
        Assert.Equal("No keys found in the 1 row LeanSQL looked at.", Assert.Single(Prompts("{}").Notes));
    }
}
