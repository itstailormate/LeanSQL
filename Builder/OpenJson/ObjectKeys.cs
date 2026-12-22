using System.Text.Json;

namespace LeanSQL.Builder.OpenJson;

/// <summary>
/// The fields of one object, from all sampled rows. The keys start at the object. Their number of items is
/// <see cref="Rows"/>, thus a row without the object counts as a row without a value. <see cref="HasBadJson"/> is true if a
/// text is not JSON for SQL Server. Pure.
/// </summary>
public sealed record ObjectKeys(IReadOnlyList<KeySample> Keys, bool HasBadJson, int Rows)
{
    /// <param name="members">The keys from the root to the object.</param>
    public static ObjectKeys Read(IReadOnlyList<string?> texts, IReadOnlyList<string> members)
    {
        var objects = new List<JsonElement>();
        var bad = false;
        foreach (var text in texts)
        {
            if (text == null) continue;
            if (ArrayKeys.Parse(text) is not { } root) bad = true;
            else if (Find(root, members) is { } found) objects.Add(found);
        }

        var tree = new JsonKey("", null);
        foreach (var item in objects) tree.Add(item);
        return new ObjectKeys(
            tree.Columns().Select(key => new KeySample(key.Members, objects.Select(key.Value).OfType<JsonElement>().ToList(), texts.Count)).ToList(),
            bad, texts.Count);
    }

    /// <summary>The object at the end of the keys. Null if this row does not have it, or if it holds a different kind of value.</summary>
    private static JsonElement? Find(JsonElement element, IReadOnlyList<string> members)
    {
        foreach (var member in members)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(member, out element)) return null;
        return element.ValueKind == JsonValueKind.Object ? element : null;
    }
}
