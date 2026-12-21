using System.IO;
using System.Text;

namespace LeanSQL.Services;

/// <summary>Turns result rows into text for the clipboard (tab-separated) and CSV files. Pure functions.</summary>
public static class ResultText
{
    public const string NullText = "NULL";

    /// <param name="columns">Column indexes to include, in output order.</param>
    /// <param name="include">Optional per-cell filter (position of the row in <paramref name="rows"/>, column); excluded cells are written empty.</param>
    public static string ToTsv(ResultSet rs, IEnumerable<string?[]> rows, IReadOnlyList<int> columns,
        bool headers, Func<int, int, bool>? include = null)
    {
        var sb = new StringBuilder();
        if (headers) sb.AppendLine(string.Join('\t', columns.Select(i => rs.Columns[i])));
        var position = 0;
        foreach (var row in rows)
        {
            var p = position++;
            sb.AppendLine(string.Join('\t', columns.Select(i =>
                include != null && !include(p, i) ? "" : row[i] ?? NullText)));
        }
        return sb.ToString();
    }

    /// <summary>Every row of a result set (memory and disk) as RFC 4180 CSV; NULL becomes an empty field.</summary>
    public static void WriteCsv(TextWriter writer, ResultSet rs) => WriteCsv(writer, rs.Columns, rs.AllRows());

    /// <summary>Header and rows as RFC 4180 CSV; NULL becomes an empty field. Used by result sets and the analysis exports.</summary>
    public static void WriteCsv(TextWriter writer, IReadOnlyList<string> headers, IEnumerable<string?[]> rows)
    {
        writer.WriteLine(string.Join(',', headers.Select(Csv)));
        foreach (var row in rows)
            writer.WriteLine(string.Join(',', row.Select(v => v == null ? "" : Csv(v))));
    }

    private static string Csv(string value) =>
        value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
