using System.Text;

namespace LeanSQL.Builder.Merge;

/// <summary>A change in a SQL. The position is that of the original SQL.</summary>
internal sealed record SqlEdit(int Offset, int Length, string Text);

/// <summary>Changes the SQL in a typed text at positions that the parser gives. All other characters stay. Pure.</summary>
internal static class SqlEdits
{
    /// <summary>Changes one text of the query.</summary>
    /// <param name="find">Gives the changes for a SQL. Its second value is the text that a parser needs before that SQL.</param>
    public static void Change(QueryText text, Func<string, string, IReadOnlyList<SqlEdit>> find)
    {
        var changed = text.Kind switch
        {
            TextKind.Sql => Sql(text.Text, text.Shape, find),
            TextKind.List => List(text.Text, find),
            _ => Value(text.Text, find)
        };
        if (changed != text.Text) text.Write(changed);
    }

    /// <summary>From the end to the start. Thus, the positions of the other changes stay correct.</summary>
    public static string Apply(string sql, IReadOnlyList<SqlEdit> edits)
    {
        if (edits.Count == 0) return sql;
        var text = new StringBuilder(sql);
        foreach (var edit in edits.OrderByDescending(e => e.Offset)) text.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Text);
        return text.ToString();
    }

    private static string List(string text, Func<string, string, IReadOnlyList<SqlEdit>> find)
    {
        var parts = TypedValue.SplitList(text);
        var changed = parts.Select(p => Value(p, find)).ToList();
        return changed.SequenceEqual(parts) ? text : string.Join(", ", changed); // the spaces of the user stay if nothing changes
    }

    /// <summary>A value box: only "=expr" is SQL.</summary>
    private static string Value(string text, Func<string, string, IReadOnlyList<SqlEdit>> find) =>
        text.TrimStart().StartsWith('=') ? Sql(text, SqlShape.Expression, find) : text;

    private static string Sql(string text, SqlShape shape, Func<string, string, IReadOnlyList<SqlEdit>> find)
    {
        // The "=" that marks SQL in a value box is not a part of the SQL.
        var start = shape == SqlShape.Expression && text.TrimStart().StartsWith('=') ? text.IndexOf('=') + 1 : 0;
        var before = shape switch
        {
            SqlShape.Expression => "SELECT ",
            SqlShape.Condition => "SELECT 1 WHERE ",
            SqlShape.Sort => "SELECT 1 ORDER BY ",
            _ => ""
        };
        return text[..start] + Apply(text[start..], find(text[start..], before));
    }
}
