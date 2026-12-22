using System.Text.Json;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// A query that reads the fields of one object as columns. It returns each row of the user one time.
/// <see cref="ExtractSql"/> makes the SQL. Pure.
/// </summary>
public sealed class ExtractQuery : JsonQuery
{
    /// <summary>JSON_VALUE returns NULL for a longer text.</summary>
    private const int MaxTextLength = 4000;

    /// <summary>The keys from the root to the object. There are no members if the root is the object.</summary>
    public required IReadOnlyList<string> Members { get; init; }

    public required IReadOnlyList<KeyColumn> Fields { get; init; }

    /// <summary>What the user must know about single fields.</summary>
    private IReadOnlyList<string> FieldNotes { get; init; } = Array.Empty<string>();

    public override QueryOption Option { get; } =
        new("Values that don't fit the type", "Stop with an error · CAST", "Become NULL · TRY_CAST");

    /// <summary>The name of the object. Null for the root.</summary>
    public string? ObjectName => Members.Count > 0 ? Members[^1] : null;

    public override IReadOnlyList<KeyList> Lists => new[] { new KeyList($"Fields of {ObjectName ?? "the JSON"}", Fields) };

    protected override IEnumerable<string> OwnNotes
    {
        get
        {
            if (GuardJson) yield return "Some rows don't hold valid JSON. Their fields are NULL.";
            foreach (var note in FieldNotes) yield return note;
            if (Fields.Count > 0)
            {
                yield return "In a column that isn't text, an empty text becomes NULL, and extra decimals are rounded.";
                yield return "In a text column, a shorter type cuts the text, and a text over 4,000 characters becomes NULL.";
            }
        }
    }

    public override string Title(string column) => $"Extract {string.Join(" → ", Members.Prepend(column))} — LeanSQL";

    public override string Write() => ExtractSql.Write(this);

    /// <param name="members">The keys from the root to the object.</param>
    /// <param name="pick">The fields that start selected, but not those with a text that is too long.</param>
    public static ExtractQuery Create(SourceQuery source, int jsonColumn, ObjectKeys keys, IReadOnlyList<string> members, KeyPick pick)
    {
        // A field that is a list only in some rows is not a list here, because the SQL also returns its plain values.
        var taken = pick.From(keys.Keys, k => k.IsJson && !k.IsMixed).Where(k => !IsTooLong(k)).ToList();
        return new ExtractQuery
        {
            Source = source,
            JsonColumn = jsonColumn,
            GuardJson = keys.HasBadJson,
            SampleRows = keys.Rows,
            Kept = KeepAll(source, jsonColumn),
            Members = members,
            Fields = keys.Keys.Select(k => Field(k, members, take: taken.Contains(k))).ToList(),
            FieldNotes = keys.Keys.SelectMany(NotesOn).ToList()
        };
    }

    private static IEnumerable<string> NotesOn(KeySample key)
    {
        var name = string.Join(".", key.Members);
        if (IsTooLong(key))
            yield return $"{name} is longer than 4,000 characters in some rows. JSON_VALUE returns NULL for those values.";
        if (key.IsMixed)
            yield return $"{name} is a list or an object in some rows, and a plain value in others. The column returns both, as text.";
    }

    private static KeyColumn Field(KeySample key, IReadOnlyList<string> members, bool take)
    {
        var type = TypeGuess.ForField(key);
        return Column(key, JsonPaths.Of(members.Concat(key.Members)), type, TypeGuess.FieldChoices(type), take);
    }

    /// <summary>Only JSON_VALUE has a limit. Thus, a nested list is never too long.</summary>
    private static bool IsTooLong(KeySample key) =>
        key.Values.Any(v => v.ValueKind == JsonValueKind.String && v.GetString()!.Length > MaxTextLength);
}
