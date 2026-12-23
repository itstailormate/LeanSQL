using System.Text.Json;
using LeanSQL.Builder.JsonWriter;
using LeanSQL.Services;

namespace LeanSQL.Views.Json;

/// <summary>
/// An array of objects as a table: one row for each item. Nested objects become columns with their path, for example
/// "question.code". Nested arrays stay JSON in one cell. <see cref="Paths"/> are the SQL JSON paths of the columns. The table is for a
/// look at the data: it has the first items and columns, and the start of a long value. <see cref="Note"/> tells what is missing. Pure.
/// </summary>
public sealed record JsonTable(IReadOnlyList<string> Columns, IReadOnlyList<string> Paths, IReadOnlyList<string?[]> Rows, string Note)
{
    public const int MaxItems = 1_000;
    public const int MaxColumns = 100;

    /// <summary>The columns come from this number of items at the start of the array.</summary>
    private const int SampleItems = 200;

    /// <summary>Returns null if <paramref name="array"/> is not an array, is empty, or has an item that is not an object.</summary>
    public static JsonTable? From(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array) return null;
        var items = array.EnumerateArray().ToList();
        if (items.Count == 0 || items.Any(i => i.ValueKind != JsonValueKind.Object)) return null;

        var all = JsonKey.ColumnsOf(items.Take(SampleItems));
        var columns = all.Take(MaxColumns).ToList();
        var note = (items.Count > MaxItems ? $" · first {MaxItems:N0} of {items.Count:N0} items" : "") +
                   (all.Count > MaxColumns ? $" · first {MaxColumns} of {all.Count:N0} columns" : "");
        return new JsonTable(columns.Select(c => string.Join(".", c.Members)).ToList(), columns.Select(c => JsonPaths.Of(c.Members)).ToList(),
            items.Take(MaxItems).Select(item => columns.Select(c => Start(c.Read(item))).ToArray()).ToList(), note);
    }

    /// <summary>The same limit as in the grid of the results, because WPF needs a very long time to measure a long text.</summary>
    private static string? Start(string? value) =>
        value is { Length: > ResultSet.PreviewChars } ? value[..ResultSet.PreviewChars] + "…" : value;
}
