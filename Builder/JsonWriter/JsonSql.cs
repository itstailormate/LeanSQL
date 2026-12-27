using System.Text;

namespace LeanSQL.Builder.JsonWriter;

/// <summary>The parts of the SQL that <see cref="OpenJsonSql"/> and <see cref="ExtractSql"/> have in common. Pure.</summary>
internal static class JsonSql
{
    private const int ColumnsPerLine = 4;

    public const string NothingSelected = "-- Tick at least one column.";

    /// <summary>
    /// Writes the start of the SQL: the variables, and the query of the user as a CTE. Returns the name of the CTE.
    /// </summary>
    public static string Begin(StringBuilder sql, SourceQuery source)
    {
        var src = UniqueName.Take("src", "", source.TakenNames.ToHashSet(StringComparer.OrdinalIgnoreCase));
        if (source.Prologue.Length > 0) sql.Append(source.Prologue).Append('\n');
        sql.Append("WITH ");
        if (source.Ctes.Length > 0) sql.Append(source.Ctes).Append("\n, "); // on a new line, because the text can end with a comment
        sql.Append(src);
        if (source.NeedsColumnList) sql.Append(" (").Append(string.Join(", ", source.Columns.Select(SqlGenerator.Name))).Append(')');
        sql.Append(" AS (\n--Origin, query part unedited\n").Append(source.Body).Append("\n)\n");
        return src;
    }

    /// <summary>Writes the SELECT list, with one entry on each line.</summary>
    public static void Select(StringBuilder sql, IEnumerable<string> lines) => sql.Append("SELECT ").Append(string.Join(",\n       ", lines));

    /// <summary>Writes the end of the SQL: the OPTION of the user, if there is one.</summary>
    public static string End(StringBuilder sql, SourceQuery source)
    {
        if (source.Option.Length > 0) sql.Append('\n').Append(source.Option);
        return sql.Append(";\n").ToString();
    }

    /// <summary>The columns of one source for the SELECT list, a few on each line.</summary>
    public static IEnumerable<string> Lines(string alias, IEnumerable<string> names) =>
        names.Select(n => $"{alias}.{SqlGenerator.Name(n)}").Chunk(ColumnsPerLine).Select(line => string.Join(", ", line));

    /// <summary>The JSON column. If some rows do not hold JSON, they give NULL.</summary>
    public static string Json(JsonQuery q, string src)
    {
        var json = $"{src}.{SqlGenerator.Name(q.Source.Columns[q.JsonColumn])}";
        return q.GuardJson ? $"CASE WHEN ISJSON({json}) = 1 THEN {json} END" : json;
    }

    /// <summary>
    /// Changes a text from the JSON to a type. SQL Server changes an empty text to 0 or 1900-01-01, and gives no error. Thus, an
    /// empty text becomes NULL first.
    /// </summary>
    public static string Cast(string text, string type, string function = "CAST") =>
        $"{function}({(TypeGuess.IsText(type) ? text : $"NULLIF({text}, '')")} AS {type})";

    /// <summary>The name of a key in SQL. An empty name goes back to the default name.</summary>
    public static string NameOf(KeyColumn key, string prefix, HashSet<string> taken)
    {
        var name = key.Name.Trim();
        return UniqueName.Take(name.Length > 0 ? name : key.DefaultName, prefix, taken);
    }

    /// <summary>JSON_VALUE for a scalar. JSON_QUERY for an object or an array, because JSON_VALUE returns NULL for those.</summary>
    public static string Read(string column, string path, bool isContainer) =>
        $"{(isContainer ? "JSON_QUERY" : "JSON_VALUE")}({SqlGenerator.Name(column)}, {PathText(path)})";

    /// <summary>
    /// A path in quotes. It gets the N prefix only if a letter needs it (for example, ő). Without the prefix, some
    /// collations lose that letter.
    /// </summary>
    public static string PathText(string path) =>
        $"{(path.All(char.IsAscii) ? "" : "N")}'{path.Replace("'", "''")}'";
}
