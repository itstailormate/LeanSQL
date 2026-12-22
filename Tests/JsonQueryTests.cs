using System.Text.Json;
using LeanSQL.Builder.OpenJson;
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
            ArrayKeys.Read(new[] { json }, JsonPaths.Levels(new[] { "orders", null, "prompts" })), pick: null);

    [Fact]
    public void Pick_exact_path_only()
    {
        var pick = new KeyPick(new[] { "$.a" });
        Assert.True(pick.Takes(Key("1", "a")));
        Assert.False(pick.Takes(Key("1", "a", "b")));
        Assert.False(pick.Takes(Key("1", "ab")));
    }

    [Fact]
    public void Pick_with_nested_takes_the_fields_below()
    {
        var pick = new KeyPick(new[] { "$.a" }, WithNested: true);
        Assert.True(pick.Takes(Key("1", "a")));
        Assert.True(pick.Takes(Key("1", "a", "b")));
        Assert.True(pick.Takes(Key("1", "a", "odd name")));
        Assert.False(pick.Takes(Key("1", "ab")));
        Assert.False(pick.Takes(Key("[1]", "a", "list")));
    }

    [Fact]
    public void Pick_of_a_list_itself_takes_it() =>
        Assert.True(new KeyPick(new[] { "$.files" }, WithNested: true).Takes(Key("[1]", "files")));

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
        Assert.Equal("Keys and types come from 1 row. Check a type if other rows hold longer or different values.", Assert.Single(q.Notes));
        Assert.Equal("No keys found in the 1 row LeanSQL looked at.", Assert.Single(Prompts("{}").Notes));
    }
}
