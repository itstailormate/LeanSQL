using System.Text;

namespace LeanSQL.Builder.OpenJson;

/// <summary>
/// Writes the SQL of an <see cref="ExtractQuery"/>: the query of the user as a CTE, and one JSON_VALUE (or JSON_QUERY) for
/// each field. It does not change the choices. Pure.
/// </summary>
public static class ExtractSql
{
    public static string Write(ExtractQuery q)
    {
        if (!q.HasColumns) return JsonSql.NothingSelected;
        var sql = new StringBuilder();
        var src = JsonSql.Begin(sql, q.Source);

        var json = JsonSql.Json(q, src);
        var from = src;
        if (q.GuardJson)
        {
            // The check is one time in the SQL, not in each field. VALUES gives one row for each row, so no row goes away.
            from += $"\nCROSS APPLY (VALUES ({json})) AS j (Json)";
            json = "j.Json";
        }

        var taken = new HashSet<string>(q.KeptNames, StringComparer.OrdinalIgnoreCase);
        var prefix = q.ObjectName is { } name ? JsonQuery.NameFor(new[] { name }) : "Json";
        var fields = q.Fields.Where(f => f.Take)
            .Select(f => $"{Value(q, f, json)} AS {SqlGenerator.Name(JsonSql.NameOf(f, prefix, taken))}").ToList();
        JsonSql.Select(sql, JsonSql.Lines(src, q.KeptNames).Concat(fields));
        sql.Append("\nFROM ").Append(from);
        return JsonSql.End(sql, q.Source);
    }

    private static string Value(ExtractQuery q, KeyColumn field, string json)
    {
        var path = JsonSql.PathText(field.FullPath);
        var fragment = $"JSON_QUERY({json}, {path})";
        var value = $"JSON_VALUE({json}, {path})";
        // Each function returns NULL for the values of the other one. Thus, a mixed field needs the two.
        if (field.Type == TypeGuess.Json) return field.IsMixed ? $"COALESCE({fragment}, {value})" : fragment;
        if (field.Type == TypeGuess.JsonValueText) return value; // JSON_VALUE already returns this type
        // SQL Server changes an empty text to 0 or 1900-01-01, and gives no error.
        if (!field.Type.StartsWith("nvarchar", StringComparison.Ordinal)) value = $"NULLIF({value}, '')";
        return $"{(q.Option.IsOn ? "TRY_CAST" : "CAST")}({value} AS {field.Type})";
    }
}
