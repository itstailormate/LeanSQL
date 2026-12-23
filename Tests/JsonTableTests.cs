using System.Text.Json;
using LeanSQL.Views.Json;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>An array of objects as a table in the JSON viewer: nested objects become columns.</summary>
public class JsonTableTests
{
    private static JsonTable? Table(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return JsonTable.From(doc.RootElement);
    }

    [Fact]
    public void Nested_objects_become_columns_with_their_path()
    {
        var table = Table("""
            [{"question":{"code":"HU4","codeText":"Send result"},"answer":{"logical":true}},
             {"question":{"code":"HU7.3","codeText":"Type"},"answer":{"text":"Screening"}}]
            """)!;
        Assert.Equal(new[] { "question.code", "question.codeText", "answer.logical", "answer.text" }, table.Columns);
        Assert.Equal(new[] { "HU4", "Send result", "true", null }, table.Rows[0]);
        Assert.Equal(new[] { "HU7.3", "Type", null, "Screening" }, table.Rows[1]);
    }

    [Fact]
    public void All_levels_of_objects_unpack_and_arrays_stay_json()
    {
        var table = Table("""[{"id":1,"a":{"b":{"c":2}},"tests":[{"x":1}],"empty":{}}]""")!;
        Assert.Equal(new[] { "id", "a.b.c", "tests", "empty" }, table.Columns);
        Assert.Equal(new[] { "1", "2", """[{"x":1}]""", "{}" }, table.Rows[0]);
    }

    [Fact]
    public void Columns_of_one_object_stay_together_when_a_later_item_has_more_keys() =>
        Assert.Equal(new[] { "a.x", "a.y", "b" }, Table("""[{"a":{"x":1},"b":2},{"a":{"y":3}}]""")!.Columns);

    [Fact]
    public void A_null_in_place_of_an_object_needs_no_column()
    {
        var table = Table("""[{"answer":null,"note":null},{"answer":{"text":"x"}}]""")!;
        Assert.Equal(new[] { "answer.text", "note" }, table.Columns);
        Assert.Equal(new string?[] { null, null }, table.Rows[0]);
    }

    [Fact]
    public void A_value_in_place_of_an_object_keeps_its_column()
    {
        var table = Table("""[{"answer":"yes"},{"answer":{"text":"x"}}]""")!;
        Assert.Equal(new[] { "answer", "answer.text" }, table.Columns);
        Assert.Equal(new[] { "yes", null }, table.Rows[0]);
        Assert.Equal(new[] { null, "x" }, table.Rows[1]);
    }

    [Fact]
    public void A_large_array_shows_its_start_and_a_note()
    {
        var table = Table($"[{string.Join(",", Enumerable.Range(0, 1_500).Select(i => $"{{\"id\":{i}}}"))}]")!;
        Assert.Equal(JsonTable.MaxItems, table.Rows.Count);
        Assert.Equal($" · first {1_000:N0} of {1_500:N0} items", table.Note);
        Assert.Equal("", Table("""[{"id":1}]""")!.Note);
    }

    [Fact]
    public void A_key_that_only_a_later_item_has_is_a_column() =>
        Assert.Equal(new[] { "id", "late" }, Table($"[{string.Join(",", Enumerable.Repeat("{\"id\":1}", 500))},{{\"late\":2}}]")!.Columns);

    [Fact]
    public void Many_keys_and_long_values_are_cut()
    {
        var table = Table($"[{{{string.Join(",", Enumerable.Range(0, 150).Select(i => $"\"k{i}\":\"{new string('x', 5_000)}\""))}}}]")!;
        Assert.Equal(JsonTable.MaxColumns, table.Columns.Count);
        Assert.Equal(" · first 100 of 150 columns", table.Note);
        Assert.Equal(1_001, table.Rows[0][0]!.Length); // with the …
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[1, 2]")]
    [InlineData("""[{"a":1}, 2]""")]
    [InlineData("""{"a":1}""")]
    public void Only_an_array_of_objects_is_a_table(string json) => Assert.Null(Table(json));
}
