using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// Keeps the meaning of typed SQL when its block gets one more source. The canvas always writes the alias before a column, but typed SQL can
/// be without it: LEN(Name). If the new source also has a Name, SQL Server gives an error, or reads the incorrect one. Pure.
/// </summary>
internal static class TypedColumns
{
    /// <summary>
    /// Writes the alias before each typed column that the new source also has. If the app is not sure which source it belongs to, it only
    /// tells the user. Call this before the block gets the new source.
    /// </summary>
    /// <param name="added">The columns of the new source.</param>
    public static void WriteAliases(MergeDraft draft, IEnumerable<BuilderColumn> added)
    {
        var block = draft.Block;
        var columns = added.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (written, uncertain) = (new List<string>(), new List<string>());
        foreach (var text in QueryTexts.Of(draft.Merged).ToList())
        {
            if (!text.IsWritten || text.Shape is not (SqlShape.Expression or SqlShape.Condition or SqlShape.Sort)) continue;
            if (text.Block is not { } own || !own.IsIn(block)) continue;
            SqlEdits.Change(text, (sql, before) =>
            {
                var edits = new List<SqlEdit>();
                foreach (var column in WithoutAlias(sql, before, columns))
                {
                    var (owner, isInside) = OwnerOf(column.Value, own, block);
                    if (isInside) continue;
                    if (owner == null)
                    {
                        uncertain.Add(column.Value);
                        continue;
                    }
                    var alias = SqlGenerator.Name(owner.Alias);
                    edits.Add(new SqlEdit(column.StartOffset - before.Length, 0, alias + "."));
                    written.Add($"{alias}.{column.Value}");
                }
                return edits;
            });
        }
        if (written.Count > 0)
            draft.Notes.Add($"{draft.Name} has columns with the same name as your typed SQL. The SQL gets the alias: {Listed(written)}.");
        if (uncertain.Count > 0)
            draft.Notes.Warn($"Your typed SQL uses {Listed(uncertain)} without an alias, and {draft.Name} has that name too. SQL Server can give " +
                             "an error, or read the wrong one. Write the alias before it.");
    }

    private static string Listed(IEnumerable<string> names) => string.Join(", ", names.Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The source that a column without an alias belongs to, from the block of the text to the block that gets the new source.
    /// <c>IsInside</c> is true if a block between them has it. Then the new source changes nothing.
    /// </summary>
    private static (BuilderTable? Owner, bool IsInside) OwnerOf(string column, QueryBlock own, QueryBlock block)
    {
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var b = own; ; b = b.Parent!)
        {
            var owners = b.Tables.Where(t => t.FindColumn(column) != null).ToList();
            if (b == block) return (owners is [var one] && !aliases.Contains(one.Alias) ? one : null, false);
            if (owners.Count > 0) return (null, true);
            if (!b.Tables.All(t => t.HasAllColumns)) return (null, false);
            aliases.UnionWith(b.Tables.Select(t => t.Alias)); // the same alias inside hides the source outside
        }
    }

    /// <summary>The columns of the SQL itself. A SELECT inside it finds its columns in its own FROM first.</summary>
    private static IReadOnlyList<Identifier> WithoutAlias(string sql, string before, IReadOnlySet<string> columns)
    {
        if (!columns.Any(c => sql.Contains(c, StringComparison.OrdinalIgnoreCase))) return Array.Empty<Identifier>(); // a fast look first
        try
        {
            if (SqlImport.FirstSelect(before + sql)?.QueryExpression is not QuerySpecification select) return Array.Empty<Identifier>();
            var uses = new OwnColumnUses(select);
            select.Accept(uses);
            return uses.Found.Where(c => c.MultiPartIdentifier?.Identifiers.Count == 1).Select(c => c.MultiPartIdentifier.Identifiers[0])
                .Where(n => columns.Contains(n.Value)).ToList();
        }
        catch (ImportException) { return Array.Empty<Identifier>(); } // correct only with the text around it, for example "1 = 1) OR (2 = 2"
    }
}
