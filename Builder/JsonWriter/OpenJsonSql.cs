using System.Text;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>
/// Writes the SQL of an <see cref="OpenJsonQuery"/>: the query of the user as a CTE, then one APPLY OPENJSON for each array
/// level. It does not change the choices. Pure.
/// </summary>
public static class OpenJsonSql
{
    /// <summary>An entry of an OPENJSON WITH list: its name in SQL, its type and its path. <c>Json</c> adds AS JSON.</summary>
    private sealed record Read(string Name, string Type, string Path, bool Json = false);

    /// <summary>A column of the result: what WITH reads for it, and its value in the SELECT if that is not the name alone.</summary>
    private sealed record Column(string Name, string? Value, params Read[] Reads);

    public static string Write(OpenJsonQuery q)
    {
        if (!q.HasColumns) return JsonSql.NothingSelected;
        var sql = new StringBuilder();
        var src = JsonSql.Begin(sql, q.Source);
        var aliases = Aliases(q.Levels, src);

        // Names: first the columns of the result, then from the outer array to the selected array. The second names of ColumnOf are last, so
        // that they do not change the name of a column.
        var taken = new HashSet<string>(q.KeptNames, StringComparer.OrdinalIgnoreCase);
        var names = q.Levels.Select(level => level.Keys.Where(k => k.Take)
            .Select(k => (Key: k, Name: JsonSql.NameOf(k, JsonQuery.NameFor(new[] { level.Level.Name }), taken))).ToList()).ToList();
        var columns = names.Select((level, i) => level.Select(c => ColumnOf(c.Key, c.Name, aliases[i], taken)).ToList()).ToList();

        JsonSql.Select(sql, JsonSql.Lines(src, q.KeptNames).Concat(columns.SelectMany((items, i) => Entries(aliases[i], items))));
        sql.Append("\nFROM ").Append(src);

        var json = JsonSql.Json(q, src);
        var path = q.Levels[0].Level.Path;
        if (path != "$") json += $", {JsonSql.PathText(path)}";

        for (var i = 0; i < q.Levels.Count; i++)
        {
            var reads = columns[i].SelectMany(c => c.Reads).ToList();
            string? next = null;
            if (i + 1 < q.Levels.Count)
            {
                // The array of the next level goes along as JSON.
                var level = q.Levels[i + 1].Level;
                next = UniqueName.Take(level.Name, "", reads.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
                reads.Add(new Read(next, "nvarchar(max)", level.Path, Json: true));
            }
            // OPENJSON without a WITH list makes a row for each key if the array is one object. Thus, there is always a list.
            if (reads.Count == 0) reads.Add(new Read("Item", "nvarchar(max)", "$", Json: true));
            sql.Append(q.Option.IsOn ? "\nOUTER APPLY OPENJSON(" : "\nCROSS APPLY OPENJSON(").Append(json).Append(')');
            AppendWith(sql, reads);
            sql.Append(" AS ").Append(aliases[i]);
            if (next != null) json = $"{aliases[i]}.{SqlGenerator.Name(next)}";
        }

        return JsonSql.End(sql, q.Source);
    }

    private static Column ColumnOf(KeyColumn key, string name, string alias, HashSet<string> taken)
    {
        string Text(string column) => $"{alias}.{SqlGenerator.Name(column)}";
        if (key.Type == TypeGuess.Json)
        {
            var json = new Read(name, "nvarchar(max)", key.Path, Json: true);
            if (!key.IsMixed) return new Column(name, null, json);
            // The key is JSON in some items and a plain value in others. AS JSON returns NULL for the plain values, thus WITH reads it two times.
            var plain = json with { Name = UniqueName.Take(name + "Plain", "", taken), Json = false };
            return new Column(name, $"COALESCE({Text(name)}, {Text(plain.Name)})", json, plain);
        }
        if (TypeGuess.IsText(key.Type)) return new Column(name, null, new Read(name, key.Type, key.Path));
        // The WITH list changes an empty text to 0 or 1900-01-01. Thus, it reads a number or a date as text.
        return new Column(name, JsonSql.Cast(Text(name), key.Type), new Read(name, TypeGuess.JsonValueText, key.Path));
    }

    /// <summary>The SELECT entries of one level, in the order of the keys: names a few on each line, a calculated value on its own line.</summary>
    private static IEnumerable<string> Entries(string alias, IReadOnlyList<Column> columns)
    {
        var names = new List<string>();
        foreach (var column in columns)
        {
            if (column.Value == null)
            {
                names.Add(column.Name);
                continue;
            }
            foreach (var line in JsonSql.Lines(alias, names)) yield return line;
            names.Clear();
            yield return $"{column.Value} AS {SqlGenerator.Name(column.Name)}";
        }
        foreach (var line in JsonSql.Lines(alias, names)) yield return line;
    }

    private static void AppendWith(StringBuilder sql, IReadOnlyList<Read> reads)
    {
        var names = reads.Select(r => SqlGenerator.Name(r.Name)).ToList();
        var nameWidth = names.Max(n => n.Length);
        var typeWidth = reads.Max(r => r.Type.Length);
        sql.Append("\nWITH (\n");
        sql.Append(string.Join(",\n", reads.Select((r, i) =>
            $"    {names[i].PadRight(nameWidth)} {r.Type.PadRight(typeWidth)} {JsonSql.PathText(r.Path)}{(r.Json ? " AS JSON" : "")}")));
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
