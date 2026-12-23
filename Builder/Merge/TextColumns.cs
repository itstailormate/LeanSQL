using System.Text.RegularExpressions;
using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// The column names of a SELECT that is SQL text. As a full query, a column can be without a name. In a CTE or a subselect, SQL Server needs
/// a different name for each column. Pure.
/// </summary>
internal static partial class TextColumns
{
    private const int MaxShown = 40;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>What is wrong with the names, in words for the user. Null if the app finds nothing.</summary>
    public static string? WhyNot(string select)
    {
        var query = (SqlImport.Parse(select).Batches.SelectMany(b => b.Statements).FirstOrDefault() as SelectStatement)?.QueryExpression;
        while (query is BinaryQueryExpression or QueryParenthesisExpression)
            query = query is BinaryQueryExpression both ? both.FirstQueryExpression : ((QueryParenthesisExpression)query).QueryExpression;
        if (query is not QuerySpecification spec) return null;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in spec.SelectElements.OfType<SelectScalarExpression>())
        {
            var name = element.ColumnName?.Value ??
                       (element.Expression as ColumnReferenceExpression)?.MultiPartIdentifier?.Identifiers.LastOrDefault()?.Value;
            if (name == null)
            {
                var text = Spaces().Replace(select.Substring(element.StartOffset, element.FragmentLength), " ");
                if (text.Length > MaxShown) text = text[..MaxShown] + "…";
                return $"the column {text} has no name. Give it a name with AS.";
            }
            if (!names.Add(name)) return $"two columns have the name {name}. Give one of them a different name with AS.";
        }
        return null;
    }
}
