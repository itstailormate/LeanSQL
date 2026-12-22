using System.Text.Json;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// What a query for a value of the JSON viewer must read: a list or an object. Each kind makes its own query.
/// <see cref="Pick"/> are the keys that start selected. Pure.
/// </summary>
public abstract record JsonTarget(KeyPick Pick)
{
    /// <summary>True if the query uses OPENJSON, which needs a compatibility level. JSON_VALUE and JSON_QUERY do not.</summary>
    public abstract bool UsesOpenJson { get; }

    /// <param name="texts">The values of the JSON column to find the keys in.</param>
    public abstract JsonQuery CreateQuery(SourceQuery source, int jsonColumn, IReadOnlyList<string?> texts);

    /// <param name="segments">The keys from the root to the selected value. An array index is null.</param>
    /// <returns>Null if the JSON is only one plain value, because then there is no key to read.</returns>
    public static JsonTarget? For(IReadOnlyList<string?> segments, JsonValueKind kind)
    {
        if (kind == JsonValueKind.Array) return new ListTarget(JsonPaths.Levels(segments), KeyPick.Below());

        // In an array, a path with an index reads only one item. Thus, the query reads the array.
        var index = segments.ToList().LastIndexOf(null);
        if (index >= 0)
            return new ListTarget(JsonPaths.Levels(segments.Take(index).ToList()), Below(segments.Skip(index + 1)));

        if (kind == JsonValueKind.Object) return new ObjectTarget(segments.OfType<string>().ToList(), KeyPick.Below());
        return segments.Count == 0 ? null : new ObjectTarget(segments.SkipLast(1).OfType<string>().ToList(), Below(segments.TakeLast(1)));
    }

    private static KeyPick Below(IEnumerable<string?> segments) => KeyPick.Below(segments.OfType<string>().ToArray());
}

/// <summary>The items of an array, as rows. <see cref="Levels"/> go from the outer array to the selected array.</summary>
public sealed record ListTarget(IReadOnlyList<ArrayLevel> Levels, KeyPick Pick) : JsonTarget(Pick)
{
    public override bool UsesOpenJson => true;

    public override JsonQuery CreateQuery(SourceQuery source, int jsonColumn, IReadOnlyList<string?> texts) =>
        OpenJsonQuery.Create(source, jsonColumn, ArrayKeys.Read(texts, Levels), Pick);
}

/// <summary>The fields of one object, as columns. <see cref="Members"/> are the keys from the root to the object.</summary>
public sealed record ObjectTarget(IReadOnlyList<string> Members, KeyPick Pick) : JsonTarget(Pick)
{
    public override bool UsesOpenJson => false;

    public override JsonQuery CreateQuery(SourceQuery source, int jsonColumn, IReadOnlyList<string?> texts) =>
        ExtractQuery.Create(source, jsonColumn, ObjectKeys.Read(texts, Members), Members, Pick);
}
