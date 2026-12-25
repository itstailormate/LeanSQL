namespace LeanSQL.Builder.JsonWriter;

public sealed record QueryLevel(ArrayLevel Level, IReadOnlyList<KeyColumn> Keys);

/// <summary>A query that reads the items of an array as rows. <see cref="OpenJsonSql"/> makes the SQL. Pure.</summary>
public sealed class OpenJsonQuery : JsonQuery
{
    /// <summary>From the outer array to the selected array.</summary>
    public required IReadOnlyList<QueryLevel> Levels { get; init; }

    /// <summary>What the user must know about single keys.</summary>
    private IReadOnlyList<string> KeyNotes { get; init; } = Array.Empty<string>();

    public override QueryOption Option { get; } = new("Rows without items", "Drop them · CROSS APPLY", "Keep them · OUTER APPLY");

    /// <summary>True: rows without items stay (OUTER APPLY). False: they go (CROSS APPLY).</summary>
    public bool KeepEmpty
    {
        get => Option.IsOn;
        set => Option.IsOn = value;
    }

    /// <summary>The selected array first, then the arrays around it. An outer array without other keys does not show.</summary>
    public override IReadOnlyList<KeyList> Lists
    {
        get
        {
            var selected = Levels[^1];
            return Levels.SkipLast(1).Reverse().Where(l => l.Keys.Count > 0)
                .Select(l => new KeyList($"Columns from {l.Level.Name} (outer level)", l.Keys))
                .Prepend(new KeyList($"Columns from each item of {selected.Level.Name}", selected.Keys)).ToList();
        }
    }

    protected override IEnumerable<string> OwnNotes
    {
        get
        {
            if (GuardJson) yield return "Some rows don't hold valid JSON. They count as rows without items.";
            foreach (var note in KeyNotes) yield return note;
            if (Levels.Any(l => l.Keys.Count > 0))
            {
                yield return RoundingNote;
                yield return "In a text column, a shorter type cuts the text.";
            }
        }
    }

    public override string Title(string column) =>
        $"Read {string.Join(" → ", Levels.Where(l => l.Level.Members.Count > 0).Select(l => l.Level.Name).Prepend(column))} as rows — LeanSQL";

    public override string Write() => OpenJsonSql.Write(this);

    /// <param name="pick">The keys of the selected array that start selected.</param>
    public static OpenJsonQuery Create(SourceQuery source, int jsonColumn, ArrayKeys keys, KeyPick pick) => new()
    {
        Source = source,
        JsonColumn = jsonColumn,
        GuardJson = keys.HasBadJson,
        SampleRows = keys.Rows,
        Kept = KeepAll(source, jsonColumn),
        Levels = keys.Levels.Select((level, i) => new QueryLevel(level.Level,
            Columns(level.Keys, i == keys.Levels.Count - 1 ? pick.From(level.Keys, k => k.IsJson && !k.IsMixed) : Array.Empty<KeySample>()))).ToList(),
        KeyNotes = keys.Levels.SelectMany(level => level.Keys).Select(MixedNote).OfType<string>().Distinct().ToList()
    };

    private static IReadOnlyList<KeyColumn> Columns(IReadOnlyList<KeySample> keys, IReadOnlyList<KeySample> taken) =>
        keys.Select(k => Column(k, take: taken.Contains(k))).ToList();

    private static KeyColumn Column(KeySample key, bool take)
    {
        var type = TypeGuess.For(key);
        return Column(key, key.Path, type, TypeGuess.Choices(type), take);
    }
}
