using System.Text.Json;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// One key of the items of an array. <see cref="Values"/> are its values that are not null, from <see cref="Items"/> items.
/// There are no members if the items are plain values (or arrays).
/// </summary>
public sealed record KeySample(IReadOnlyList<string> Members, IReadOnlyList<JsonElement> Values, int Items)
{
    public string Path => JsonPaths.Of(Members);

    /// <summary>The number of items that have a value for the key.</summary>
    public int Found => Values.Count;

    /// <summary>True if the key must stay JSON: it holds an array, or an object without keys.</summary>
    public bool IsJson => Values.Any(HoldsJson);

    /// <summary>True if some items hold JSON for the key, and others hold a plain value.</summary>
    public bool IsMixed => IsJson && !Values.All(HoldsJson);

    private static bool HoldsJson(JsonElement value) => value.ValueKind is JsonValueKind.Array or JsonValueKind.Object;
}

public sealed record LevelKeys(ArrayLevel Level, IReadOnlyList<KeySample> Keys);

/// <summary>
/// The keys of the items at each level, from the outer array to the selected array. <see cref="HasBadJson"/> is true if
/// a text is not JSON for SQL Server. <see cref="Rows"/> is the number of texts. Pure.
/// </summary>
public sealed record ArrayKeys(IReadOnlyList<LevelKeys> Levels, bool HasBadJson, int Rows)
{
    public static ArrayKeys Read(IReadOnlyList<string?> texts, IReadOnlyList<ArrayLevel> levels)
    {
        var items = levels.Select(_ => new List<JsonElement>()).ToList();
        var rows = JsonRows.Read(texts);
        foreach (var root in rows.Roots) Collect(root, levels, 0, items);
        return new ArrayKeys(
            levels.Select((level, i) => new LevelKeys(level, KeysOf(items[i], i + 1 < levels.Count ? levels[i + 1].Members : null))).ToList(),
            rows.HasBadJson, rows.Count);
    }

    /// <summary>
    /// Adds the items of this level, and then the items of the arrays in them. An object in place of the array is one item,
    /// as in OPENJSON.
    /// </summary>
    private static void Collect(JsonElement element, IReadOnlyList<ArrayLevel> levels, int level, List<List<JsonElement>> items)
    {
        if (JsonRows.At(element, levels[level].Members) is not { } value) return;
        var found = value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray().ToList(),
            JsonValueKind.Object => new List<JsonElement> { value },
            _ => new List<JsonElement>()
        };
        items[level].AddRange(found);
        if (level + 1 == levels.Count) return;
        foreach (var item in found) Collect(item, levels, level + 1, items);
    }

    /// <summary>The keys of the items, without the array that the next level reads (<paramref name="next"/>).</summary>
    private static IReadOnlyList<KeySample> KeysOf(List<JsonElement> items, IReadOnlyList<string>? next)
    {
        var keys = new List<KeySample>();
        var plain = items.Where(i => i.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)).ToList();
        if (plain.Count > 0 && next is not { Count: 0 }) keys.Add(new KeySample(Array.Empty<string>(), plain, items.Count));

        keys.AddRange(JsonKey.SamplesOf(items, items.Count).Where(key => next == null || !key.Members.SequenceEqual(next)));
        return keys;
    }
}
