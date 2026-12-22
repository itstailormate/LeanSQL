using System.Text.RegularExpressions;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// One array on the way to the selected array. <see cref="Members"/> are the keys from the item of the level before it
/// (or from the root). There are no members if the item is the array.
/// </summary>
public sealed record ArrayLevel(IReadOnlyList<string> Members)
{
    /// <summary>The SQL JSON path from the item of the level before it, for example $.prompts.</summary>
    public string Path => JsonPaths.Of(Members);

    /// <summary>The key of the array, for example "prompts".</summary>
    public string Name => Members.Count > 0 ? Members[^1] : "Item";
}

/// <summary>SQL JSON paths. Pure.</summary>
public static partial class JsonPaths
{
    /// <summary>.name, or ."odd name" if it is not a plain identifier (the path syntax of SQL Server).</summary>
    public static string Member(string name) =>
        PlainName().IsMatch(name) ? "." + name : ".\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>The path of the keys. If there are no keys, the path is $.</summary>
    public static string Of(IEnumerable<string> members) => "$" + string.Concat(members.Select(Member));

    /// <summary>
    /// The arrays to read, from the outer array to the selected array. A null segment is an array index. The levels do
    /// not use the index, because the query reads all items of each array.
    /// </summary>
    public static IReadOnlyList<ArrayLevel> Levels(IReadOnlyList<string?> segments)
    {
        var levels = new List<ArrayLevel>();
        var members = new List<string>();
        foreach (var segment in segments)
        {
            if (segment != null)
            {
                members.Add(segment);
                continue;
            }
            levels.Add(new ArrayLevel(members.ToList()));
            members.Clear();
        }
        levels.Add(new ArrayLevel(members));
        return levels;
    }

    // A name with a $ (for example, $type) needs quotes.
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex PlainName();
}
