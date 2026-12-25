using System.Text;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// Writes the SQL of an <see cref="OpenJsonQuery"/>: the query of the user as a CTE, then one APPLY OPENJSON for each array
/// level. It does not change the choices. Pure.
/// </summary>
public static class OpenJsonSql
{
    /// <summary>
    /// A column of an OPENJSON WITH list: its name in SQL, its type and its path. <c>Json</c> adds AS JSON. If there is a
    /// <c>CastTo</c>, WITH reads the value as text, and the SELECT changes it to that type. <c>Plain</c> is a second name for a key
    /// that is JSON in some items and a plain value in others: AS JSON returns NULL for the plain values, thus WITH reads the key two times.
    /// </summary>
    private sealed record Item(string Name, string Type, string Path, bool Json = false, string? CastTo = null, string? Plain = null);

    public static string Write(OpenJsonQuery q)
    {
        if (!q.HasColumns) return JsonSql.NothingSelected;
        var sql = new StringBuilder();
        var src = JsonSql.Begin(sql, q.Source);
        var aliases = Aliases(q.Levels, src);

        // Names: first the columns of the result, then from the outer array to the selected array. The second names are last, so that
        // they do not change the name of a column.
        var taken = new HashSet<string>(q.KeptNames, StringComparer.OrdinalIgnoreCase);
        var columns = q.Levels.Select(level => level.Keys.Where(k => k.Take).Select(k => ColumnOf(k, level.Level, taken)).ToList()).ToList();
        foreach (var level in columns)
            for (var i = 0; i < level.Count; i++)
                if (level[i].Plain is { } plain) level[i] = level[i] with { Plain = UniqueName.Take(plain, "", taken) };
        var lists = columns.Select(level => level.SelectMany(c => new[] { c.Name, c.Plain }).OfType<string>().ToList()).ToList();

        JsonSql.Select(sql, JsonSql.Lines(src, q.KeptNames).Concat(columns.SelectMany((items, i) => Entries(aliases[i], items))));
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
        var name = JsonSql.NameOf(key, JsonQuery.NameFor(new[] { level.Name }), taken);
        if (key.Type == TypeGuess.Json) return new Item(name, "nvarchar(max)", key.Path, Json: true, Plain: key.IsMixed ? name + "Plain" : null);
        // The WITH list changes an empty text to 0 or 1900-01-01. Thus, it reads a number or a date as text.
        return TypeGuess.IsText(key.Type)
            ? new Item(name, key.Type, key.Path)
            : new Item(name, TypeGuess.JsonValueText, key.Path, CastTo: key.Type);
    }

    /// <summary>The SELECT entries of one level, in the order of the keys: texts a few on each line, a calculated value on its own line.</summary>
    private static IEnumerable<string> Entries(string alias, IReadOnlyList<Item> items)
    {
        var texts = new List<string>();
        foreach (var item in items)
        {
            if (item is { CastTo: null, Plain: null })
            {
                texts.Add(item.Name);
                continue;
            }
            foreach (var line in JsonSql.Lines(alias, texts)) yield return line;
            texts.Clear();
            var name = SqlGenerator.Name(item.Name);
            var value = item.Plain is { } plain
                ? $"COALESCE({alias}.{name}, {alias}.{SqlGenerator.Name(plain)})"
                : JsonSql.Cast($"{alias}.{name}", item.CastTo!);
            yield return $"{value} AS {name}";
        }
        foreach (var line in JsonSql.Lines(alias, texts)) yield return line;
    }

    private static void AppendWith(StringBuilder sql, IEnumerable<Item> columns)
    {
        var items = columns.SelectMany(c => c.Plain is { } plain ? new[] { c, c with { Name = plain, Json = false } } : new[] { c }).ToList();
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
