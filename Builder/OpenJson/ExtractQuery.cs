using System.Text.Json;

namespace LeanSQL.Builder.OpenJson;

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

    /// <summary>The fields with a text that is too long for JSON_VALUE, for example customer.note.</summary>
    private IReadOnlyList<string> TooLong { get; init; } = Array.Empty<string>();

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
            foreach (var name in TooLong)
                yield return $"{name} is longer than 4,000 characters in some rows. JSON_VALUE returns NULL for those values.";
        }
    }

    public override string Title(string column) => $"Extract {string.Join(" → ", Members.Prepend(column))} — LeanSQL";

    public override string Write() => ExtractSql.Write(this);

    /// <param name="members">The keys from the root to the object.</param>
    /// <param name="pick">The selected fields. Null: all fields, but not the nested lists.</param>
    public static ExtractQuery Create(SourceQuery source, int jsonColumn, ObjectKeys keys, IReadOnlyList<string> members, KeyPick? pick) => new()
    {
        Source = source,
        JsonColumn = jsonColumn,
        GuardJson = keys.HasBadJson,
        SampleRows = keys.Rows,
        Kept = KeepAll(source, jsonColumn),
        Members = members,
        Fields = keys.Keys.Select(k => Field(k, take: !IsTooLong(k) && (pick?.Takes(k) ?? !k.IsJson))).ToList(),
        TooLong = keys.Keys.Where(IsTooLong).Select(k => string.Join(".", k.Members)).ToList()
    };

    private static KeyColumn Field(KeySample key, bool take)
    {
        var type = TypeGuess.ForField(key);
        return Column(key, type, TypeGuess.FieldChoices(type), take);
    }

    /// <summary>JSON_QUERY has no limit. Thus, a field that stays JSON is never too long.</summary>
    private static bool IsTooLong(KeySample key) =>
        !key.IsJson && key.Values.Any(v => v.ValueKind == JsonValueKind.String && v.GetString()!.Length > MaxTextLength);
}
