using System.Text.RegularExpressions;

namespace LeanSQL.Builder;

/// <summary>
/// Finds the subselects that use the alias of an outer source in their text. The builder does not change that text when the
/// user renames the alias. Thus, the app tells the user.
/// </summary>
public static class AliasUse
{
    /// <summary>The names of the subselects with APPLY in <paramref name="block"/> that use <paramref name="alias"/>.</summary>
    public static IReadOnlyList<string> InSubselects(Query q, QueryBlock block, string alias) =>
        block.Tables
            .Where(t => t.Apply != ApplyKind.None && t.Block != null && Uses(SqlGenerator.Block(q, t.Block), alias))
            .Select(t => t.Name)
            .ToList();

    /// <summary>
    /// True if the SQL has "alias.column" and no source of its own with that alias. This looks at the text only.
    /// </summary>
    internal static bool Uses(string sql, string alias)
    {
        var name = $@"(?:\[{Regex.Escape(alias)}\]|{Regex.Escape(alias)})";
        bool Has(string pattern) => Regex.IsMatch(sql, pattern, RegexOptions.IgnoreCase);
        return Has($@"(?<![\w.\]]){name}\s*\.") && !Has($@"[\w\])]\s+(?:AS\s+)?{name}(?![\w\]]|\s*\.)");
    }
}
