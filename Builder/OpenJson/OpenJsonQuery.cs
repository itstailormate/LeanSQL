using System.Text.Json;

namespace LeanSQL.Builder.OpenJson;

/// <summary>A column of the result of the user. <see cref="Keep"/> is true if the new query returns it.</summary>
public sealed class KeptColumn
{
    public required string Name { get; init; }
    public bool Keep { get; set; }
}

/// <summary>A key as a column of the new query. The user can change its name and type, and select it or not.</summary>
public sealed class KeyColumn
{
    public required string Path { get; init; }
    public required string DefaultName { get; init; }
    public required string Name { get; set; }
    public required string Type { get; set; }
    public bool Take { get; set; }

    /// <summary>One value of the key, as JSON text.</summary>
    public required string Sample { get; init; }

    /// <summary>The number of items that have a value for the key, of <see cref="Items"/>.</summary>
    public int Found { get; init; }
    public int Items { get; init; }
}

public sealed record QueryLevel(ArrayLevel Level, IReadOnlyList<KeyColumn> Keys);

/// <summary>The choices of the user in the OPENJSON writer. <see cref="OpenJsonSql"/> makes the SQL from them. Pure.</summary>
public sealed class OpenJsonQuery
{
    private const int SampleLength = 60;

    public required SourceQuery Source { get; init; }

    /// <summary>The index of the column that holds the JSON.</summary>
    public required int JsonColumn { get; init; }

    /// <summary>True if some rows do not hold JSON. Then the query reads only the rows that do.</summary>
    public bool GuardJson { get; init; }

    /// <summary>True: rows without items stay (OUTER APPLY). False: they go (CROSS APPLY).</summary>
    public bool KeepEmpty { get; set; }

    public required IReadOnlyList<KeptColumn> Kept { get; init; }

    /// <summary>From the outer array to the selected array.</summary>
    public required IReadOnlyList<QueryLevel> Levels { get; init; }

    /// <summary>The number of rows that the keys and the types come from.</summary>
    public int SampleRows { get; init; }

    public bool HasColumns => Kept.Any(k => k.Keep) || Levels.Any(l => l.Keys.Any(k => k.Take));

    /// <param name="picked">The paths of the selected keys of the selected array. Null: all keys, but not the nested lists.</param>
    public static OpenJsonQuery Create(SourceQuery source, int jsonColumn, ArrayKeys keys, IReadOnlyCollection<string>? picked) => new()
    {
        Source = source,
        JsonColumn = jsonColumn,
        GuardJson = keys.HasBadJson,
        SampleRows = keys.Rows,
        Kept = source.Columns.Select((name, i) => new KeptColumn { Name = name, Keep = i != jsonColumn }).ToList(),
        Levels = keys.Levels.Select((level, i) => new QueryLevel(level.Level,
            level.Keys.Select(k => Column(k, take: i == keys.Levels.Count - 1 && (picked?.Contains(k.Path) ?? !k.IsJson))).ToList())).ToList()
    };

    private static KeyColumn Column(KeySample key, bool take)
    {
        var name = NameFor(key.Members);
        return new KeyColumn
        {
            Path = key.Path, DefaultName = name, Name = name, Type = TypeGuess.For(key), Take = take,
            Sample = key.Values.Count == 0 ? "null" : Sample(key.Values[0]), Found = key.Found, Items = key.Items
        };
    }

    private static string Sample(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) return $"[ {value.GetArrayLength()} ] nested list";
        var text = value.ValueKind == JsonValueKind.String ? $"\"{value.GetString()}\"" : value.GetRawText();
        text = text.ReplaceLineEndings(" ");
        return text.Length <= SampleLength ? text : text[..SampleLength] + "…";
    }

    /// <summary>question.code → QuestionCode. A plain value gets the name Value.</summary>
    internal static string NameFor(IEnumerable<string> members)
    {
        var name = new System.Text.StringBuilder();
        foreach (var member in members)
        {
            var start = true; // the first letter of each word gets upper case
            foreach (var c in member)
            {
                if (char.IsLetterOrDigit(c) || c == '_') name.Append(start ? char.ToUpperInvariant(c) : c);
                start = !char.IsLetterOrDigit(c);
            }
        }
        return name.Length > 0 ? name.ToString() : "Value";
    }
}
