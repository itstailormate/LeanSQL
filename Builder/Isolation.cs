using LeanSQL.Builder.Import;

namespace LeanSQL.Builder;

/// <summary>
/// Runs one block of a query alone: a CTE, a subselect, or a part of a UNION. All rules read the SQL of the block. Thus, they are
/// the same for the pickers and for SQL that the user typed. Pure.
/// </summary>
public static class Isolation
{
    /// <summary>
    /// The variables, the CTEs that the block needs, and the block. The ORDER BY of the result and the text after it belong to the full
    /// query. Thus, they are not in this SQL.
    /// </summary>
    public static string Sql(Query q, QueryBlock block)
    {
        // A CTE runs through its name. Thus, a recursive CTE and column names after the name also work.
        var body = block.Role == BlockRole.Cte ? $"SELECT *\nFROM {SqlGenerator.Name(block.Name!)}" : SqlGenerator.Block(q, block);
        return $"{SqlGenerator.VariablesText(q)}{SqlGenerator.WithText(q, NeededCtes(q, block))}{body};";
    }

    /// <summary>Why the block cannot run alone, in words for the user. Null if it can.</summary>
    public static string? WhyNot(Query q, QueryBlock block)
    {
        if (block.Role == BlockRole.Part && q.Parts.Count == 1) return "Open a CTE or a subselect first.";
        if (block.Tables.Count == 0 && !block.IsRaw) return "Add tables to it first.";

        var sql = SqlGenerator.Block(q, block);
        for (var outer = block.Parent; outer != null; outer = outer.Parent)
            foreach (var source in outer.Tables)
                if (AliasUse.ColumnOf(sql, source.Alias) is { } column)
                    return $"It uses {column} from {q.Label(outer)}, so it can't run alone.";
        return null;
    }

    /// <summary>The CTEs that the block reads, directly or through a different CTE, in the sequence of the query.</summary>
    private static IReadOnlyList<QueryBlock> NeededCtes(Query q, QueryBlock block)
    {
        var needed = new List<QueryBlock>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usable = q.CtesUsableIn(block);
        if (block.Role == BlockRole.Cte) needed.Add(block);
        if (!AddNames(q, block, names)) return usable.Concat(needed).ToList();

        // From the last CTE to the first, because a CTE can read only the CTEs before it.
        foreach (var cte in usable.Reverse())
        {
            if (!names.Contains(cte.Name!)) continue;
            needed.Insert(0, cte);
            if (!AddNames(q, cte, names)) return usable.Concat(needed.Where(b => b == block)).ToList();
        }
        return needed;
    }

    /// <summary>Adds the tables without a schema that a block reads. False if its SQL does not parse: then all the CTEs stay.</summary>
    private static bool AddNames(Query q, QueryBlock block, HashSet<string> names)
    {
        try { names.UnionWith(StatementUses.Of(SqlImport.Parse(SqlGenerator.Block(q, block))).TablesWithoutSchema); }
        catch (ImportException) { return false; }
        return true;
    }
}
