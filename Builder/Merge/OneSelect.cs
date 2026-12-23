using System.Text.RegularExpressions;
using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// Makes one SELECT of a query. A CTE or a subselect on the canvas is one SELECT without an ORDER BY, and each of its columns has its own
/// name. A query with more parts, or with an ORDER BY that selects the rows, becomes SQL text. Pure.
/// </summary>
internal static partial class OneSelect
{
    private const int MaxShown = 40;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>Changes <paramref name="added"/>. After that, its first part is the SELECT.</summary>
    /// <exception cref="MergeRefused">The SQL text has a column without its own name.</exception>
    public static void Make(Query added, QueryEnd end, MergePair pair, MergeNotes notes)
    {
        var main = added.Parts[0];
        if (NameColumns(main))
            notes.Add($"{pair.FromTitle} shows all columns (*), and some have the same name. Now each one gets its own name.");

        var sortSelectsRows = end.Offset.Length > 0 || (added.Parts.Count == 1 && added.OrderBy.Count > 0 && HasTop(main));
        if (added.OrderBy.Count > 0 && !sortSelectsRows)
        {
            added.OrderBy.Clear();
            notes.Warn($"The sort of {pair.FromTitle} is left out. SQL Server doesn't allow ORDER BY in a CTE, subselect or UNION part " +
                       $"without TOP. Sort in {pair.ToTitle} instead.");
        }
        if (end.Option.Length > 0) notes.Warn($"{end.Option} is left out, because it can only be at the end of the full query.");

        if (added.Parts.Count > 1 || sortSelectsRows)
        {
            var why = WhyText(added, end);
            KeepAsText(main, SqlGenerator.Body(added, end.Offset), why);
            notes.Add($"{pair.FromTitle} is added as SQL text, because {why}. You can edit it as SQL, but not in the canvas view.");
        }
        if (main.RawSql is { } text && WhyNoNames(text) is { } reason)
            throw new MergeRefused($"{pair.FromTitle} can't go into another query yet: {reason}");
    }

    /// <summary>
    /// SELECT * is not permitted in a CTE if two columns have the same name. Then each column gets a tick, and the SQL gives it its own
    /// name. Returns true if the method did this.
    /// </summary>
    public static bool NameColumns(QueryBlock block)
    {
        if (block.IsRaw || block.Outputs.Count > 0 || !block.HasAllColumns) return false;
        var names = block.AllColumns().Select(c => c.Column).ToList();
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Count) return false;
        block.TickAllColumns();
        return true;
    }

    private static bool HasTop(QueryBlock block) => block.RawSql is { } sql
        ? SqlImport.FirstSelect(sql) is { QueryExpression: QuerySpecification { TopRowFilter: not null } }
        : block.UseTop;

    private static string WhyText(Query q, QueryEnd end) =>
        q.Parts.Count > 1
            ? $"it has {q.Parts.Count} parts joined with {string.Join(" and ", q.SetOps.Select(SqlGenerator.SetOperatorText).Distinct())}"
        : end.Offset.Length > 0 ? "it uses OFFSET"
        : "it uses TOP together with ORDER BY";

    private static void KeepAsText(QueryBlock block, string sql, string why)
    {
        var columns = block.HasAllColumns ? block.ResultColumns() : null; // before its sources go
        block.Clear();
        (block.RawSql, block.RawReason, block.RawColumns) = (sql, why, columns);
    }

    /// <summary>
    /// As a full query, a column can be without a name. In a CTE or a subselect, SQL Server needs a different name for each column. Null if
    /// the app finds nothing wrong.
    /// </summary>
    private static string? WhyNoNames(string sql)
    {
        if (SelectColumns.FirstSelect(SqlImport.FirstSelect(sql)?.QueryExpression) is not { } select) return null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in select.SelectElements.OfType<SelectScalarExpression>())
        {
            if (SelectColumns.NameOf(column) is not { } name)
            {
                var text = Spaces().Replace(sql.Substring(column.StartOffset, column.FragmentLength), " ");
                return $"the column {(text.Length > MaxShown ? text[..MaxShown] + "…" : text)} has no name. Give it a name with AS.";
            }
            if (!names.Add(name)) return $"two columns have the name {name}. Give one of them a different name with AS.";
        }
        return null;
    }
}
