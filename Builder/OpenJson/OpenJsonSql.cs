using System.Text;

namespace LeanSQL.Builder.OpenJson;

/// <summary>
/// Writes the SQL of an <see cref="OpenJsonQuery"/>: the query of the user as a CTE, then one APPLY OPENJSON for each array
/// level. It does not change the choices. Pure.
/// </summary>
public static class OpenJsonSql
{
    /// <summary>A column of an OPENJSON WITH list: its name in SQL, its type and its path. <c>Json</c> adds AS JSON.</summary>
    private sealed record Item(string Name, string Type, string Path, bool Json);

    public static string Write(OpenJsonQuery q)
    {
        if (!q.HasColumns) return JsonSql.NothingSelected;
        var sql = new StringBuilder();
        var src = JsonSql.Begin(sql, q.Source);
        var aliases = Aliases(q.Levels, src);

        // Names: first the columns of the result, then from the outer array to the selected array.
        var taken = new HashSet<string>(q.KeptNames, StringComparer.OrdinalIgnoreCase);
        var columns = q.Levels.Select(level => level.Keys.Where(k => k.Take).Select(k => ColumnOf(k, level.Level, taken)).ToList()).ToList();
        var lists = columns.Select(level => level.Select(c => c.Name).ToList()).ToList();

        JsonSql.Select(sql, JsonSql.Lines(src, q.KeptNames).Concat(lists.SelectMany((names, i) => JsonSql.Lines(aliases[i], names))));
        sql.Append("\nFROM ").Append(src);

        var json = JsonSql.Json(q, src);
        var path = q.Levels[0].Level.Path;
        if (path != "$") json += $", {JsonSql.PathText(path)}";

        for (var i = 0; i < q.Levels.Count; i++)
        {
            var items = columns[i];
            string? next = null;
            if (i + 1 < q.Levels.Count)
            {
                // The array of the next level goes along as JSON.
                var level = q.Levels[i + 1].Level;
                next = UniqueName.Take(level.Name, "", lists[i].ToHashSet(StringComparer.OrdinalIgnoreCase));
                items.Add(new Item(next, "nvarchar(max)", level.Path, Json: true));
            }
            // OPENJSON without a WITH list makes a row for each key if the array is one object. Thus, there is always a list.
            if (items.Count == 0) items.Add(new Item("Item", "nvarchar(max)", "$", Json: true));
            sql.Append(q.KeepEmpty ? "\nOUTER APPLY OPENJSON(" : "\nCROSS APPLY OPENJSON(").Append(json).Append(')');
            AppendWith(sql, items);
            sql.Append(" AS ").Append(aliases[i]);
            if (next != null) json = $"{aliases[i]}.{SqlGenerator.Name(next)}";
        }

        return JsonSql.End(sql, q.Source);
    }

    private static Item ColumnOf(KeyColumn key, ArrayLevel level, HashSet<string> taken)
    {
        var json = key.Type == TypeGuess.Json;
        return new Item(JsonSql.NameOf(key, JsonQuery.NameFor(new[] { level.Name }), taken), json ? "nvarchar(max)" : key.Type, key.Path, json);
    }

    private static void AppendWith(StringBuilder sql, IReadOnlyList<Item> items)
    {
        var names = items.Select(i => SqlGenerator.Name(i.Name)).ToList();
        var nameWidth = names.Max(n => n.Length);
        var typeWidth = items.Max(i => i.Type.Length);
        sql.Append("\nWITH (\n");
        sql.Append(string.Join(",\n", items.Select((item, i) =>
            $"    {names[i].PadRight(nameWidth)} {item.Type.PadRight(typeWidth)} {JsonSql.PathText(item.Path)}{(item.Json ? " AS JSON" : "")}")));
        sql.Append("\n)");
    }

    /// <summary>The first letter of the name of each array (orders → o). A repeated letter gets a number.</summary>
    private static IReadOnlyList<string> Aliases(IReadOnlyList<QueryLevel> levels, string src)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { src };
        return levels.Select(l =>
        {
            var first = char.ToLowerInvariant(l.Level.Name.FirstOrDefault('j'));
            return UniqueName.Take(char.IsAsciiLetter(first) ? first.ToString() : "j", "", taken);
        }).ToList();
    }
}
