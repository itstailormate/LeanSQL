using System.Text.Json;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// The fields of one object, from all sampled rows. The keys start at the object. Their number of items is
/// <see cref="Rows"/>, thus a row without the object counts as a row without a value. <see cref="HasBadJson"/> is true if a
/// text is not JSON for SQL Server. Pure.
/// </summary>
public sealed record ObjectKeys(IReadOnlyList<KeySample> Keys, bool HasBadJson, int Rows)
{
    /// <param name="members">The keys from the root to the object. A row that holds a different kind of value there has no fields.</param>
    public static ObjectKeys Read(IReadOnlyList<string?> texts, IReadOnlyList<string> members)
    {
        var rows = JsonRows.Read(texts);
        var objects = rows.Roots.Select(root => JsonRows.At(root, members)).OfType<JsonElement>()
            .Where(value => value.ValueKind == JsonValueKind.Object).ToList();
        return new ObjectKeys(JsonKey.SamplesOf(objects, rows.Count).ToList(), rows.HasBadJson, rows.Count);
    }
}
