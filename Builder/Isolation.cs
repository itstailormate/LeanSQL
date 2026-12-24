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
        var ctes = CtesReadBy(q, block);
        if (block.Role == BlockRole.Cte) ctes = ctes.Append(block).ToList();
        return $"{SqlGenerator.VariablesText(q)}{SqlGenerator.WithText(q, ctes)}{body};";
    }

    /// <summary>
    /// True if a run of the query, or of one of its blocks alone, still has this SQL. The positions of the boxes have no effect.
    /// </summary>
    public static bool StillGives(Query q, string sql) => !q.IsEmpty &&
        (SqlGenerator.Generate(q, signed: true) == CanvasLayout.Without(sql) ||
         q.AllBlocks().Any(b => WhyNot(q, b) == null && Sql(q, b) == sql));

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

    /// <summary>
    /// The CTEs that the block reads, directly or through a different CTE, in the sequence of the query. All the CTEs if a SQL does
    /// not parse. The block itself is not in the list.
    /// </summary>
    internal static IReadOnlyList<QueryBlock> CtesReadBy(Query q, QueryBlock block)
    {
        var usable = q.CtesUsableIn(block);
        var needed = new List<QueryBlock>();
        try
        {
            var names = TableNames(q, block);
            // From the last CTE to the first, because a CTE can read only the CTEs before it.
            foreach (var cte in usable.Reverse().Where(c => names.Contains(c.Name!)))
            {
                needed.Insert(0, cte);
                names.UnionWith(TableNames(q, cte));
            }
        }
        catch (ImportException) { needed = usable.ToList(); }
        return needed;
    }

    /// <summary>True for a recursive CTE. Also true if its SQL does not parse, because then the app cannot know.</summary>
    internal static bool ReadsItself(Query q, QueryBlock cte)
    {
        try { return TableNames(q, cte).Contains(cte.Name!); }
        catch (ImportException) { return true; }
    }

    /// <summary>The tables without a schema that a block reads.</summary>
    private static HashSet<string> TableNames(Query q, QueryBlock block) =>
        StatementUses.Of(SqlImport.Parse(SqlGenerator.Block(q, block))).TablesWithoutSchema;
}
