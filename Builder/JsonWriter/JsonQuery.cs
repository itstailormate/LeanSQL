using System.Text.Json;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>A column of the result of the user. <see cref="Keep"/> is true if the new query returns it.</summary>
public sealed class KeptColumn
{
    public required string Name { get; init; }
    public bool Keep { get; set; }
}

/// <summary>A key as a column of the new query. The user can change its name and type, and select it or not.</summary>
public sealed class KeyColumn
{
    /// <summary>The path from the item of the array, or from the object.</summary>
    public required string Path { get; init; }

    /// <summary>The path from the root, if the query reads the key directly from the JSON column. If not, the same as <see cref="Path"/>.</summary>
    public required string FullPath { get; init; }

    public required string DefaultName { get; init; }
    public required string Name { get; set; }
    public required string Type { get; set; }

    /// <summary>The types that the user can select.</summary>
    public required IReadOnlyList<string> Types { get; init; }

    /// <summary>True if some items hold JSON for the key, and others hold a plain value.</summary>
    public bool IsMixed { get; init; }

    public bool Take { get; set; }

    /// <summary>One value of the key, as JSON text.</summary>
    public required string Sample { get; init; }

    /// <summary>The number of items (or rows) that have a value for the key, of <see cref="Items"/>.</summary>
    public int Found { get; init; }
    public int Items { get; init; }
}

/// <summary>Keys that show together in the writer.</summary>
public sealed record KeyList(string Heading, IReadOnlyList<KeyColumn> Keys);

/// <summary>A choice between two rules, for example CROSS APPLY and OUTER APPLY.</summary>
public sealed class QueryOption(string heading, string off, string on)
{
    public string Heading => heading;
    public string Off => off;
    public string On => on;
    public bool IsOn { get; set; }
}

/// <summary>
/// The choices of the user in the JSON writer, and the texts that the window shows. There are two kinds:
/// <see cref="OpenJsonQuery"/> reads the items of an array as rows, and <see cref="ExtractQuery"/> reads the fields of an
/// object as columns. Pure.
/// </summary>
public abstract class JsonQuery
{
    private const int SampleLength = 60;

    public required SourceQuery Source { get; init; }

    /// <summary>The index of the column that holds the JSON.</summary>
    public required int JsonColumn { get; init; }

    /// <summary>True if some rows do not hold JSON. Then the query reads only the rows that do.</summary>
    public bool GuardJson { get; init; }

    /// <summary>The number of rows that the keys and the types come from.</summary>
    public int SampleRows { get; init; }

    public required IReadOnlyList<KeptColumn> Kept { get; init; }

    /// <summary>The one rule that the user can change for the full query.</summary>
    public abstract QueryOption Option { get; }

    /// <summary>The keys, in the sequence of the window. The first list is the selected array or object.</summary>
    public abstract IReadOnlyList<KeyList> Lists { get; }

    /// <summary>The notes of this kind of query.</summary>
    protected abstract IEnumerable<string> OwnNotes { get; }

    /// <summary>The title of the window. <paramref name="column"/> is the name of the JSON column.</summary>
    public abstract string Title(string column);

    public abstract string Write();

    public bool HasColumns => Kept.Any(k => k.Keep) || Lists.Any(l => l.Keys.Any(k => k.Take));

    public IEnumerable<string> KeptNames => Kept.Where(k => k.Keep).Select(k => k.Name);

    /// <summary>What is different from the query of the user, and the limits of the guess.</summary>
    public IReadOnlyList<string> Notes => Source.Notes.Concat(OwnNotes).Append(Lists[0].Keys.Count == 0
        ? $"No keys found in the {Rows(SampleRows)} LeanSQL looked at."
        : $"Keys and types come from {Rows(SampleRows)}. Check a type if other rows hold longer or different values.").ToList();

    protected const string RoundingNote = "In a column that isn't text, an empty text becomes NULL, and extra decimals are rounded.";

    /// <summary>The note on a key that holds JSON in some items and a plain value in others. Null for other keys.</summary>
    protected static string? MixedNote(KeySample key) => !key.IsMixed ? null
        : $"{(key.Members.Count == 0 ? "An item" : string.Join(".", key.Members))} is a list or an object in some rows, " +
          "and a plain value in others. The column returns both, as text.";

    private static string Rows(int count) => count == 1 ? "1 row" : $"{count:N0} rows";

    /// <summary>All columns of the result, but not the JSON column.</summary>
    protected static IReadOnlyList<KeptColumn> KeepAll(SourceQuery source, int jsonColumn) =>
        source.Columns.Select((name, i) => new KeptColumn { Name = name, Keep = i != jsonColumn }).ToList();

    protected static KeyColumn Column(KeySample key, string fullPath, string type, IReadOnlyList<string> types, bool take)
    {
        var name = NameFor(key.Members);
        return new KeyColumn
        {
            Path = key.Path, FullPath = fullPath, DefaultName = name, Name = name, Type = type, Types = types, Take = take, IsMixed = key.IsMixed,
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
