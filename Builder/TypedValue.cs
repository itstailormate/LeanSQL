using System.Globalization;
using System.Text;

namespace LeanSQL.Builder;

/// <summary>
/// The values that the user types in the builder, as SQL. "=expr" is SQL, text in quotes stays as typed, NULL is NULL.
/// The name of a declared variable is that variable. All other text is a number or becomes a text literal.
/// </summary>
public static class TypedValue
{
    private static readonly HashSet<string> NumericTypes = new(StringComparer.OrdinalIgnoreCase)
        { "int", "bigint", "smallint", "tinyint", "decimal", "numeric", "float", "real", "money", "smallmoney", "bit" };

    /// <summary>
    /// A value compared with a column of <paramref name="type"/>. Numbers stay bare only for numeric columns, and for
    /// counts (<paramref name="numeric"/>).
    /// </summary>
    /// <remarks>
    /// If the type is not known (a #temp table, a calculated column), text is Unicode: without N, a database with a Latin code page loses ő. For
    /// a varchar column, it is not: with N, SQL Server possibly does not use the index.
    /// </remarks>
    /// <param name="variables">The declared variables. "@x" is a variable only if it is one of them. If not, it is text.</param>
    public static string ForColumn(string typed, string type, bool numeric = false, IReadOnlySet<string>? variables = null) =>
        ToSql(typed, bareNumbers: numeric || IsNumericType(type), unicode: BaseType(type) is "" or "expression" or "nvarchar" or "nchar" or "ntext" or "sysname", variables);

    /// <summary>
    /// A THEN or ELSE value, or a COALESCE fallback. There is no column type: numbers stay bare, and text is Unicode.
    /// Empty means NULL.
    /// </summary>
    public static string ForResult(string typed, IReadOnlySet<string>? variables = null) =>
        typed.Trim().Length == 0 ? "NULL" : ToSql(typed, bareNumbers: true, unicode: true, variables);

    /// <summary>"decimal(18,2)" → true: the values of this column type are bare numbers in SQL.</summary>
    public static bool IsNumericType(string type) => NumericTypes.Contains(BaseType(type));

    /// <summary>"a, 'b, c', =ISNULL(d, e)" → a | 'b, c' | =ISNULL(d, e). Commas in quotes and in brackets do not split the text.</summary>
    public static IReadOnlyList<string> SplitList(string list)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var depth = 0;

        void Add()
        {
            if (current.ToString().Trim() is { Length: > 0 } part) parts.Add(part);
            current.Clear();
        }

        foreach (var ch in list)
        {
            if (ch == '\'') quoted = !quoted;
            else if (!quoted && ch is '(' or '[') depth++;
            else if (!quoted && ch is ')' or ']') depth = Math.Max(0, depth - 1);

            if (ch == ',' && !quoted && depth == 0) Add();
            else current.Append(ch);
        }
        Add();
        return parts;
    }

    private static string ToSql(string typed, bool bareNumbers, bool unicode, IReadOnlySet<string>? variables)
    {
        var v = typed.Trim();
        if (v.StartsWith('=')) return v[1..].Trim();
        if (v.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return "NULL";
        if (variables?.Contains(v) == true) return v;
        if (IsQuoted(v) || (bareNumbers && IsNumber(v))) return v;
        return (unicode ? "N'" : "'") + v.Replace("'", "''") + "'";
    }

    private static bool IsQuoted(string v)
    {
        var literal = v.StartsWith('N') || v.StartsWith('n') ? v[1..] : v;
        return literal.Length >= 2 && literal[0] == '\'' && literal[^1] == '\'';
    }

    /// <summary>A number as T-SQL writes it. "1,000" is not one, because a comma has a different meaning in SQL.</summary>
    private static bool IsNumber(string v) =>
        decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);

    /// <summary>"[NVARCHAR](50)" → "nvarchar". SQL Server accepts a type in upper case and in brackets.</summary>
    internal static string BaseType(string type) => type.Split('(')[0].Trim().Trim('[', ']').ToLowerInvariant();
}
