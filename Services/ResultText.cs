using System.IO;
using System.Text;

namespace LeanSQL.Services;

/// <summary>Changes result rows into text for the clipboard (tab-separated) and for CSV files. These are pure functions.</summary>
public static class ResultText
{
    /// <summary>"1 row", "2 rows".</summary>
    public static string RowCount(long count) => count == 1 ? "1 row" : $"{count:N0} rows";

    public const string NullText = "NULL";

    /// <summary>Rows for the clipboard. A value that Excel would split into more cells goes in quotes, and Excel shows it without them.</summary>
    /// <param name="columns">The column indexes to include, in the output sequence.</param>
    /// <param name="include">An optional filter for each cell (the position of the row in <paramref name="rows"/>, the
    /// column). Excluded cells are empty in the output.</param>
    public static string ToTsv(ResultSet rs, IEnumerable<string?[]> rows, IReadOnlyList<int> columns,
        bool headers, Func<int, int, bool>? include = null)
    {
        var sb = new StringBuilder();
        if (headers) sb.AppendLine(string.Join('\t', columns.Select(i => Tsv(rs.Columns[i]))));
        var position = 0;
        foreach (var row in rows)
        {
            var p = position++;
            sb.AppendLine(string.Join('\t', columns.Select(i =>
                include != null && !include(p, i) ? "" : Tsv(row[i] ?? NullText))));
        }
        return sb.ToString();
    }

    /// <summary>The question before a copy or an export of a result with missing rows. Null if the result has all its rows.</summary>
    /// <param name="stopped">A cancel or an error stopped the query (<see cref="ResultSet.Partial"/>).</param>
    /// <param name="diskFull">Rows after the memory limit are lost (<see cref="ResultSet.OverflowFailed"/>).</param>
    /// <param name="action">"Export" or "Copy".</param>
    public static string? IncompleteQuestion(bool stopped, bool diskFull, string action) =>
        diskFull ? $"The disk was full or almost full, so some rows are missing. {action} the others?"
        : stopped ? $"The query stopped before the last row. {action} the rows that arrived?"
        : null;

    /// <summary>All rows of a result set (memory and disk) as RFC 4180 CSV. NULL becomes an empty field.</summary>
    public static void WriteCsv(TextWriter writer, ResultSet rs, char separator) => WriteCsv(writer, rs.Columns, rs.AllRows(), separator);

    /// <summary>The header and the rows as RFC 4180 CSV. NULL becomes an empty field. Result sets and analysis exports use this.</summary>
    public static void WriteCsv(TextWriter writer, IReadOnlyList<string> headers, IEnumerable<string?[]> rows, char separator)
    {
        string Csv(string value) => value.Contains(separator) || value.AsSpan().IndexOfAny("\"\r\n") >= 0 ? Quoted(value) : value;

        writer.WriteLine(string.Join(separator, headers.Select(Csv)));
        foreach (var row in rows)
            writer.WriteLine(string.Join(separator, row.Select(v => v == null ? "" : Csv(v))));
    }

    /// <summary>In text from the clipboard, Excel reads a quote only at the start of a value as the start of a quoted value.</summary>
    private static string Tsv(string value) => value.StartsWith('"') || value.AsSpan().IndexOfAny("\t\r\n") >= 0 ? Quoted(value) : value;

    private static string Quoted(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}
