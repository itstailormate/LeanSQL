using System.Text;

namespace LeanSQL.Builder;

/// <summary>Moves SQL to the right, for its place in brackets. Pure.</summary>
internal static class SqlIndent
{
    private const string Indent = "    ";

    /// <summary>
    /// The SQL with four spaces before each line. A line that starts in a text in quotes (or in a name in brackets) stays as it is. With
    /// more spaces, the text would have a different value, and the query could return different rows.
    /// </summary>
    public static string Of(string sql)
    {
        var result = new StringBuilder(sql.Length + 64).Append(Indent);
        for (var i = 0; i < sql.Length;)
        {
            var end = EndOfPart(sql, i);
            var part = sql.AsSpan(i, end - i);
            result.Append(part);
            if (part is "\n") result.Append(Indent);
            i = end;
        }
        return result.ToString();
    }

    /// <summary>The end of the part that starts at <paramref name="i"/>: a text, a name, a comment, or one character.</summary>
    private static int EndOfPart(string sql, int i) => sql[i] switch
    {
        '\'' or '"' => EndOfQuotes(sql, i, sql[i]),
        '[' => EndOfQuotes(sql, i, ']'),
        '-' when Has(sql, i, "--") => sql.IndexOf('\n', i) is >= 0 and var line ? line : sql.Length, // a quote in a comment starts no text
        '/' when Has(sql, i, "/*") => EndOfComment(sql, i),
        _ => i + 1
    };

    /// <summary>Two end characters are one character of the text.</summary>
    private static int EndOfQuotes(string sql, int start, char quote)
    {
        for (var i = start + 1; i < sql.Length; i++)
        {
            if (sql[i] != quote) continue;
            if (i + 1 == sql.Length || sql[i + 1] != quote) return i + 1;
            i++;
        }
        return sql.Length;
    }

    /// <summary>In T-SQL, a comment can contain a different comment.</summary>
    private static int EndOfComment(string sql, int start)
    {
        var depth = 0;
        for (var i = start; i < sql.Length - 1; i++)
        {
            if (Has(sql, i, "/*")) depth++;
            else if (Has(sql, i, "*/")) depth--;
            else continue;
            i++;
            if (depth == 0) return i + 1;
        }
        return sql.Length;
    }

    private static bool Has(string sql, int i, string mark) => string.CompareOrdinal(sql, i, mark, 0, mark.Length) == 0;
}
