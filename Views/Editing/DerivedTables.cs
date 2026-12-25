using System.IO;
using System.Text.RegularExpressions;
using LeanSQL.Services;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Views.Editing;

/// <summary>A CTE (WITH name AS (…)) or a subselect in FROM / JOIN ((SELECT …) AS alias), and the SELECT in it.</summary>
public sealed record DerivedTable(string Name, bool IsCte, string Body, IReadOnlyList<string>? ListedColumns)
{
    public string KindText => IsCte ? "CTE" : "subselect";
}

/// <summary>One item of a SELECT list: a named column, or a * (alias.* is optional).</summary>
public sealed record SelectItem(string? Name, bool IsStar, string? Qualifier);

/// <summary>
/// Finds the CTEs and FROM subselects in a script, for autocomplete. It uses the text (it matches brackets, and
/// skips strings and comments). Thus, it operates while the outer query is only partly typed. It parses only each
/// body. If a body does not parse, it has no columns. Pure.
/// </summary>
public static partial class DerivedTables
{
    public static Dictionary<string, DerivedTable> Find(string text)
    {
        var found = new Dictionary<string, DerivedTable>(StringComparer.OrdinalIgnoreCase);
        FindCtes(text, found);
        FindSubselects(text, found);
        return found;
    }

    /// <summary>WITH a [(cols)] AS (…), b [(cols)] AS (…), …</summary>
    private static void FindCtes(string text, Dictionary<string, DerivedTable> found)
    {
        foreach (Match with in CteStart().Matches(text))
        {
            var match = with;
            while (match.Success)
            {
                var open = match.Index + match.Length - 1;
                var close = CloseOf(text, open);
                var body = text[(open + 1)..(close < 0 ? text.Length : close)];
                var name = Unquote(match.Groups["name"].Value);
                found.TryAdd(name, new DerivedTable(name, true, body, Listed(match.Groups["cols"])));
                if (close < 0) break; // the user still types it

                match = NextCte().Match(text, close + 1); // ", next AS (" immediately after the body
            }
        }
    }

    /// <summary>FROM / JOIN / APPLY (SELECT …) [AS] alias [(cols)]</summary>
    private static void FindSubselects(string text, Dictionary<string, DerivedTable> found)
    {
        foreach (Match start in SubselectStart().Matches(text))
        {
            var open = start.Index + start.Length - 1;
            var close = CloseOf(text, open);
            if (close < 0) continue;
            var body = text[(open + 1)..close];
            if (!SelectBody().IsMatch(body)) continue; // for example FROM (a JOIN b …)

            var alias = AliasAfter().Match(text, close + 1);
            if (!alias.Success) continue;
            var name = Unquote(alias.Groups["alias"].Value);
            if (SqlWords.Keywords.Contains(name)) continue; // FROM (SELECT …) WHERE: no alias at this time
            found.TryAdd(name, new DerivedTable(name, false, body, Listed(alias.Groups["cols"])));
        }
    }

    /// <summary>
    /// The SELECT list of a body (the first part of a UNION): the names as they come out. The method keeps * items, and
    /// the caller expands them. It skips columns without a name. Returns null if the body does not parse.
    /// </summary>
    public static IReadOnlyList<SelectItem>? SelectItems(string body) => LargeStack.Run(body, () => ReadItems(body));

    private static IReadOnlyList<SelectItem>? ReadItems(string body)
    {
        var fragment = new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(body), out var errors);
        if (errors.Count > 0 || fragment is not TSqlScript script ||
            script.Batches.SelectMany(b => b.Statements).FirstOrDefault() is not SelectStatement select)
            return null;

        var e = select.QueryExpression;
        while (true)
        {
            if (e is BinaryQueryExpression binary) e = binary.FirstQueryExpression;
            else if (e is QueryParenthesisExpression parenthesis) e = parenthesis.QueryExpression;
            else break;
        }
        if (e is not QuerySpecification spec) return null;

        var items = new List<SelectItem>();
        foreach (var element in spec.SelectElements)
        {
            switch (element)
            {
                case SelectStarExpression star:
                    items.Add(new SelectItem(null, true, star.Qualifier?.Identifiers.LastOrDefault()?.Value));
                    break;
                case SelectScalarExpression { ColumnName: { } alias }:
                    items.Add(new SelectItem(alias.Value, false, null));
                    break;
                case SelectScalarExpression { Expression: ColumnReferenceExpression { ColumnType: ColumnType.Regular } column }:
                    items.Add(new SelectItem(column.MultiPartIdentifier.Identifiers[^1].Value, false, null));
                    break;
            }
        }
        return items;
    }

    /// <summary>
    /// The ")" that matches the "(" at <paramref name="open"/>. It skips strings, [names] and comments. Returns -1 if
    /// the bracket is not closed.
    /// </summary>
    public static int CloseOf(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            var ch = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (ch is '\'' or '"' or '[')
            {
                var end = text.IndexOf(ch == '[' ? ']' : ch, i + 1);
                if (end < 0) return -1;
                i = end;
            }
            else if (ch == '-' && next == '-')
            {
                var end = text.IndexOf('\n', i);
                if (end < 0) return -1;
                i = end;
            }
            else if (ch == '/' && next == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return -1;
                i = end + 1;
            }
            else if (ch == '(') depth++;
            else if (ch == ')' && --depth == 0) return i;
        }
        return -1;
    }

    private static IReadOnlyList<string>? Listed(Group cols) =>
        cols.Success ? cols.Value.Split(',').Select(c => Unquote(c.Trim())).Where(c => c.Length > 0).ToList() : null;

    private static string Unquote(string name) => name.Trim().TrimStart('[').TrimEnd(']');

    private const string Name = @"(?<name>\[[^\]]+\]|[A-Za-z_@#][\w@#$]*)";
    private const string Columns = @"(?:\s*\((?<cols>[^()]*)\))?";

    [GeneratedRegex(@"\bWITH\s+" + Name + Columns + @"\s+AS\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex CteStart();

    [GeneratedRegex(@"\G\s*,\s*" + Name + Columns + @"\s+AS\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex NextCte();

    [GeneratedRegex(@"\b(?:FROM|JOIN|APPLY)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex SubselectStart();

    [GeneratedRegex(@"^\s*(?:\(\s*)*(?:SELECT|WITH)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SelectBody();

    [GeneratedRegex(@"\G\s*(?:AS\s+)?(?<alias>\[[^\]]+\]|[A-Za-z_][\w$]*)(?:\s*\((?<cols>[^()]*)\))?", RegexOptions.IgnoreCase)]
    private static partial Regex AliasAfter();
}
