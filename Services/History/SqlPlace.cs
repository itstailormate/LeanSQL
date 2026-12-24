using System.IO;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Services.History;

/// <summary>
/// Finds the SQL of a run in the text of its tab, but only if the statement did not change. "DELETE FROM dbo.Orders" is not in
/// "DELETE FROM dbo.Orders WHERE Id = 5": if the app selected the first part, F5 would run a different statement than the user sees. Pure.
/// </summary>
public static class SqlPlace
{
    /// <param name="next">The word after the SQL at the time of the run (<see cref="NextWord"/>), or "" if the full text ran.</param>
    /// <returns>The position, without the spaces around the SQL. Null if the text does not have the SQL now, or if it is in a comment.</returns>
    public static (int Start, int Length)? Find(string text, string sql, string next)
    {
        var part = sql.Trim();
        if (part.Length == 0 || !text.Contains(part, StringComparison.Ordinal)) return null;
        if (text.AsSpan().Trim().Length == part.Length) return (text.IndexOf(part, StringComparison.Ordinal), part.Length);

        var words = Words(text);
        var edges = words.Select(w => w.Offset).Append(text.Length).ToHashSet(); // a match must not cut a word, a text or a comment
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
        {
            var end = at + part.Length;
            if (edges.Contains(at) && edges.Contains(end) && EndsHere(words, end, next)) return (at, part.Length);
        }
        return null;
    }

    /// <summary>The first word after a position. "" if there is none, or only comments.</summary>
    public static string NextWord(string text, int end) => NextWord(Words(text), end);

    private static bool EndsHere(IList<TSqlParserToken> words, int end, string next)
    {
        if (words.LastOrDefault(w => w.Offset < end && IsSql(w))?.Text == ";") return true;
        var now = NextWord(words, end);
        return now is "" or ";" || now.Equals("GO", StringComparison.OrdinalIgnoreCase) || now.Equals(next, StringComparison.OrdinalIgnoreCase);
    }

    private static string NextWord(IList<TSqlParserToken> words, int end) => words.FirstOrDefault(w => w.Offset >= end && IsSql(w))?.Text ?? "";

    private static bool IsSql(TSqlParserToken word) => word.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment
        or TSqlTokenType.MultilineComment or TSqlTokenType.EndOfFile);

    /// <summary>All parts of the text, also the spaces and comments. Empty if the text has an open quote or comment: then nothing is found.</summary>
    private static IList<TSqlParserToken> Words(string text)
    {
        var words = new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(text), out var errors);
        return words == null || errors.Count > 0 ? Array.Empty<TSqlParserToken>() : words;
    }
}
