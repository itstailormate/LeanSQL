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

    [Theory]
    [InlineData(JsonValueKind.Array, "list: $.orders", "orders")]
    [InlineData(JsonValueKind.Object, "object: $.shop.payment", "shop", "payment")]
    [InlineData(JsonValueKind.Object, "object: $")]
    [InlineData(JsonValueKind.Number, "object: $.shop.payment | $.price", "shop", "payment", "price")]
    [InlineData(JsonValueKind.Null, "object: $.payment | $.cards", "payment", "cards")]
    [InlineData(JsonValueKind.Number, "object: $ | $.id", "id")]
    [InlineData(JsonValueKind.Object, "list: $.orders", "orders", null)] // null: an item of the list
    [InlineData(JsonValueKind.Object, "list: $.orders | $.customer", "orders", null, "customer")]
    [InlineData(JsonValueKind.String, "list: $.orders $.prompts | $.a.b", "orders", null, "prompts", null, "a", "b")]
    [InlineData(JsonValueKind.Number, "list: $.ids", "ids", null)]
    [InlineData(JsonValueKind.Object, "list: $.a $", "a", null, null)]
    [InlineData(JsonValueKind.Number, "nothing")]
    public void The_target_of_a_place(JsonValueKind kind, string expected, params string?[] segments) => Assert.Equal(expected, Describe(segments, kind));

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
}
