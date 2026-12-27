using System.Text.Json;
using LeanSQL.Builder.JsonWriter;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>What the writer reads for a selected value of the JSON viewer: a list, or the fields of an object.</summary>
public class JsonTargetTests
{
    private static string?[] At(params string?[] segments) => segments;

    /// <summary>"kind: paths | picked", for example "object: $.payment | $.price".</summary>
    private static string Describe(string?[] segments, JsonValueKind kind)
    {
        var target = JsonTarget.For(segments, kind);
        var place = target switch
        {
            ListTarget list => "list: " + string.Join(" ", list.Levels.Select(l => l.Path)),
            ObjectTarget o => "object: " + JsonPaths.Of(o.Members),
            _ => "nothing"
        };
        if (target == null) return place;
        Assert.True(target.Pick.WithNested);
        var path = Assert.Single(target.Pick.Paths);
        return path == "$" ? place : $"{place} | {path}"; // $ is all keys
    }

    [Fact]
    public void Target_array() => Assert.Equal("list: $.orders", Describe(At("orders"), JsonValueKind.Array));

    [Fact]
    public void Target_object() => Assert.Equal("object: $.shop.payment", Describe(At("shop", "payment"), JsonValueKind.Object));

    [Fact]
    public void Target_root_object() => Assert.Equal("object: $", Describe(At(), JsonValueKind.Object));

    [Fact]
    public void Target_field() => Assert.Equal("object: $.shop.payment | $.price", Describe(At("shop", "payment", "price"), JsonValueKind.Number));

    [Fact]
    public void Target_null_field() => Assert.Equal("object: $.payment | $.cards", Describe(At("payment", "cards"), JsonValueKind.Null));

    [Fact]
    public void Target_field_of_the_root() => Assert.Equal("object: $ | $.id", Describe(At("id"), JsonValueKind.Number));

    [Fact]
    public void Target_item_of_a_list() => Assert.Equal("list: $.orders", Describe(At("orders", null), JsonValueKind.Object));

    [Fact]
    public void Target_object_in_a_list() =>
        Assert.Equal("list: $.orders | $.customer", Describe(At("orders", null, "customer"), JsonValueKind.Object));

    [Fact]
    public void Target_field_in_the_inner_list() =>
        Assert.Equal("list: $.orders $.prompts | $.a.b", Describe(At("orders", null, "prompts", null, "a", "b"), JsonValueKind.String));

    [Fact]
    public void Target_plain_item() => Assert.Equal("list: $.ids", Describe(At("ids", null), JsonValueKind.Number));

    [Fact]
    public void Target_list_in_a_list() => Assert.Equal("list: $.a $", Describe(At("a", null, null), JsonValueKind.Object));

    [Fact]
    public void Each_target_makes_its_kind_of_query()
    {
        JsonQuery Create(string?[] segments, JsonValueKind kind) => JsonTarget.For(segments, kind)!.CreateQuery(
            SourceQuery.For("SELECT Payload FROM dbo.Requests", 0, new[] { "Payload" }), 0, new[] { """{"orders":[{"id":1,"code":"x"}],"total":5}""" });

        var list = Create(At("orders", null, "id"), JsonValueKind.Number);
        Assert.IsType<OpenJsonQuery>(list);
        Assert.Equal("$.id", Assert.Single(list.Lists[0].Keys, k => k.Take).Path);

        var fields = Create(At("total"), JsonValueKind.Number);
        Assert.IsType<ExtractQuery>(fields);
        Assert.Equal("$.total", Assert.Single(fields.Lists[0].Keys, k => k.Take).Path);
    }

    [Fact]
    public void Only_a_list_needs_the_compatibility_level_of_openjson()
    {
        Assert.True(JsonTarget.For(At("orders"), JsonValueKind.Array)!.UsesOpenJson);
        Assert.False(JsonTarget.For(At(), JsonValueKind.Object)!.UsesOpenJson);
    }

    [Fact]
    public void Target_root_value() => Assert.Equal("nothing", Describe(At(), JsonValueKind.Number));
}
