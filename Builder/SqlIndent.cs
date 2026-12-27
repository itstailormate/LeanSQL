using System.Text;
using LeanSQL.Services;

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
            var end = SqlParts.EndOf(sql, i);
            var part = sql.AsSpan(i, end - i);
            result.Append(part);
            if (part is "\n") result.Append(Indent);
            i = end;
        }
        return result.ToString();
    }
}
