using System.IO;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder;

/// <summary>
/// Finds and renames variables in SQL text. It uses the tokens of the T-SQL parser. Thus, text in quotes, comments and longer
/// names do not confuse it. Pure.
/// </summary>
internal static class VariableText
{
    /// <summary>The variables in a SQL text, each name one time. System values such as @@ROWCOUNT are not variables.</summary>
    public static IReadOnlyList<string> NamesIn(string sql) =>
        Tokens(sql).Select(t => t.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// The variables in a value box: those of "=expr", or the one variable that is the full value. All other text is a value, and
    /// has no variables.
    /// </summary>
    public static IReadOnlyList<string> NamesInValue(string typed, IReadOnlySet<string> declared) =>
        IsSql(typed) || declared.Contains(typed.Trim()) ? NamesIn(typed) : Array.Empty<string>();

    public static bool Uses(string sql, string name) =>
        sql.Contains(name, StringComparison.OrdinalIgnoreCase) && Tokens(sql).Any(t => Same(t.Text, name));

    public static string Rename(string sql, string from, string to)
    {
        if (!sql.Contains(from, StringComparison.OrdinalIgnoreCase)) return sql;
        var text = new StringBuilder(sql);
        foreach (var token in Tokens(sql).Where(t => Same(t.Text, from)).OrderByDescending(t => t.Offset))
            text.Remove(token.Offset, token.Text.Length).Insert(token.Offset, to);
        return text.ToString();
    }

    /// <summary>The same as <see cref="Uses"/>, for the text of a value box.</summary>
    public static bool ValueUses(string typed, string name) => IsSql(typed) ? Uses(typed, name) : Same(typed.Trim(), name);

    /// <summary>The same as <see cref="Rename"/>, for the text of a value box.</summary>
    public static string RenameInValue(string typed, string from, string to) => ValueUses(typed, from) ? Rename(typed, from, to) : typed;

    private static bool IsSql(string typed) => typed.TrimStart().StartsWith('=');

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<TSqlParserToken> Tokens(string sql)
    {
        if (!sql.Contains('@')) return Array.Empty<TSqlParserToken>();
        var tokens = new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(sql), out _);
        return tokens?.Where(t => t.Text is ['@', not '@', ..]) ?? Array.Empty<TSqlParserToken>();
    }
}
