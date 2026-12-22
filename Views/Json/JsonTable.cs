using System.Text.Json;
using LeanSQL.Builder.JsonWriter;

namespace LeanSQL.Views.Json;

/// <summary>
/// An array of objects as a table: one row for each item. Nested objects become columns with their path, for example
/// "question.code". Nested arrays stay JSON in one cell. <see cref="Paths"/> are the SQL JSON paths of the columns. Pure.
/// </summary>
public sealed record JsonTable(IReadOnlyList<string> Columns, IReadOnlyList<string> Paths, IReadOnlyList<string?[]> Rows)
{
    /// <summary>The columns come from this number of items at the start of the array.</summary>
    private const int SampleItems = 200;

    /// <summary>Returns null if <paramref name="array"/> is not an array, is empty, or has an item that is not an object.</summary>
    public static JsonTable? From(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array) return null;
        var items = array.EnumerateArray().ToList();
        if (items.Count == 0 || items.Any(i => i.ValueKind != JsonValueKind.Object)) return null;

        var columns = JsonKey.ColumnsOf(items.Take(SampleItems));
        return new JsonTable(columns.Select(c => string.Join(".", c.Members)).ToList(), columns.Select(c => JsonPaths.Of(c.Members)).ToList(),
            items.Select(item => columns.Select(c => c.Read(item)).ToArray()).ToList());
    }
}
