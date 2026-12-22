using System.Text.Json;

namespace LeanSQL.Builder.OpenJson;

/// <summary>
/// What a query for a value of the JSON viewer must read. <see cref="Pick"/> are the keys that start selected. Null: all
/// keys, but not the nested lists. Pure.
/// </summary>
public abstract record JsonTarget(KeyPick? Pick)
{
    /// <param name="segments">The keys from the root to the selected value. An array index is null.</param>
    /// <returns>Null if the JSON is only one plain value, because then there is no key to read.</returns>
    public static JsonTarget? For(IReadOnlyList<string?> segments, JsonValueKind kind)
    {
        if (kind == JsonValueKind.Array) return new ListTarget(JsonPaths.Levels(segments), null);

        // In an array, a path with an index reads only one item. Thus, the query reads the array.
        var index = segments.ToList().LastIndexOf(null);
        if (index >= 0)
            return new ListTarget(JsonPaths.Levels(segments.Take(index).ToList()), PickOf(segments.Skip(index + 1)));

        if (kind == JsonValueKind.Object) return new ObjectTarget(segments.OfType<string>().ToList(), null);
        return segments.Count == 0 ? null : new ObjectTarget(segments.SkipLast(1).OfType<string>().ToList(), PickOf(segments.TakeLast(1)));
    }

    private static KeyPick? PickOf(IEnumerable<string?> segments)
    {
        var members = segments.OfType<string>().ToList();
        return members.Count == 0 ? null : new KeyPick(new[] { JsonPaths.Of(members) }, WithNested: true);
    }
}

/// <summary>The items of an array, as rows. <see cref="Levels"/> go from the outer array to the selected array.</summary>
public sealed record ListTarget(IReadOnlyList<ArrayLevel> Levels, KeyPick? Pick) : JsonTarget(Pick);

/// <summary>The fields of one object, as columns. <see cref="Members"/> are the keys from the root to the object.</summary>
public sealed record ObjectTarget(IReadOnlyList<string> Members, KeyPick? Pick) : JsonTarget(Pick);
