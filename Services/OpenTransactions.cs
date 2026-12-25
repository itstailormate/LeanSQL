using System.IO;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Services;

/// <summary>
/// The open transactions of one connection, and the rule when to ask the server for their number. The question changes @@ROWCOUNT for the
/// next run. Thus, the app asks only if a transaction is possible. It does not see a transaction that a procedure leaves open.
/// </summary>
internal sealed partial class OpenTransactions
{
    private bool _implicit;

    /// <summary>The number after the last run (@@TRANCOUNT).</summary>
    public int Count { get; set; }

    /// <summary>
    /// True if a transaction can be open after this script. Call this one time for each run: with implicit transactions, each later
    /// script can open one, and its text does not show it.
    /// </summary>
    public bool MustCheck(string script)
    {
        var code = Code(script);
        _implicit |= SwitchesImplicitOn().IsMatch(code);
        return Count > 0 || _implicit || Starts().IsMatch(code);
    }

    /// <summary>The connection closed. The server rolled its transactions back.</summary>
    public void Reset()
    {
        Count = 0;
        _implicit = false;
    }

    /// <summary>The words of the script with one space between them, without comments, texts and quoted names.</summary>
    private static string Code(string script)
    {
        if (!script.Contains("TRAN", StringComparison.OrdinalIgnoreCase) &&
            !script.Contains("ANSI_DEFAULTS", StringComparison.OrdinalIgnoreCase)) return ""; // most scripts, also very long ones
        var tokens = new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(script), out _);
        return string.Join(' ', tokens.Where(t => t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment
            or TSqlTokenType.MultilineComment or TSqlTokenType.QuotedIdentifier or TSqlTokenType.AsciiStringLiteral
            or TSqlTokenType.UnicodeStringLiteral or TSqlTokenType.AsciiStringOrQuotedIdentifier)).Select(t => t.Text));
    }

    [GeneratedRegex(@"\bBEGIN (?:DISTRIBUTED )?TRAN(?:SACTION)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Starts();

    /// <summary>One SET can switch a list of options. ANSI_DEFAULTS includes IMPLICIT_TRANSACTIONS.</summary>
    [GeneratedRegex(@"\bSET (?:\w+ , )*(?:IMPLICIT_TRANSACTIONS|ANSI_DEFAULTS) (?:, \w+ )*ON\b", RegexOptions.IgnoreCase)]
    private static partial Regex SwitchesImplicitOn();
}
