using System.IO;
using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>The text after the ORDER BY of a query, in its three parts. A part that is not there is empty.</summary>
/// <param name="Offset">OFFSET … FETCH …: it selects rows, the same as TOP.</param>
/// <param name="For">FOR JSON or FOR XML: only at the end of the full query.</param>
/// <param name="Option">OPTION (…): only at the end of the full query.</param>
internal sealed record QueryEnd(string Offset, string For, string Option)
{
    public static QueryEnd Of(string suffix)
    {
        var tokens = new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(suffix), out _);
        int Start(TSqlTokenType type, int otherwise) => tokens.FirstOrDefault(t => t.TokenType == type)?.Offset ?? otherwise;
        var option = Start(TSqlTokenType.Option, suffix.Length);
        var output = Math.Min(Start(TSqlTokenType.For, option), option);
        var hasOffset = tokens.Any(t => t.Offset < output && t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment
            or TSqlTokenType.MultilineComment or TSqlTokenType.EndOfFile));
        return new QueryEnd(hasOffset ? suffix[..output].Trim() : "", suffix[output..option].Trim(), suffix[option..].Trim());
    }

    /// <summary>True if a SELECT that is kept as written has a TOP. Then its ORDER BY selects the rows.</summary>
    public static bool HasTop(string select) =>
        SqlImport.Parse(select).Batches.SelectMany(b => b.Statements).FirstOrDefault() is
            SelectStatement { QueryExpression: QuerySpecification { TopRowFilter: not null } };
}
