using LeanSQL.Builder.Import;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// Each name in FROM must have the same meaning after the merge. A CTE gets a new name if the target already has that name. A table gets
/// the name of its database if the target runs in a different one. If the app is not sure of all names, it refuses. Pure.
/// </summary>
internal sealed class MergeNames
{
    private readonly MergePair _pair;
    private readonly IReadOnlySet<string> _from; // the names without a schema in each query
    private readonly IReadOnlySet<string> _to;

    private MergeNames(MergePair pair, IReadOnlySet<string> from, IReadOnlySet<string> to) => (_pair, _from, _to) = (pair, from, to);

    /// <exception cref="MergeRefused">The SQL of a query has an error.</exception>
    public static MergeNames Of(MergePair pair) => new(pair, Read(pair.From, pair.FromTitle), Read(pair.To, pair.ToTitle));

    /// <summary>The names of the two queries: CTEs, and tables without a schema.</summary>
    public IEnumerable<string> All => _from.Concat(_to);

    /// <summary>Changes the names in <paramref name="added"/>, a copy of the added query.</summary>
    /// <exception cref="MergeRefused">A name would have a different meaning, or the app cannot read a typed SQL.</exception>
    public void Change(Query added, MergeNotes notes)
    {
        // The tables of the added query that a CTE of the target would hide.
        var hidden = _from.Where(n => !HasCte(_pair.From, n) && HasCte(_pair.To, n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var renamed = NewCteNames(added);
        var schemas = _pair.OtherDatabase != null ? DatabaseNames.SchemasIn(SqlGenerator.Generate(_pair.From)) : new HashSet<string>();
        try
        {
            SqlNames.Rewrite(added, new NameRules(renamed, _pair.From.Database, _pair.OtherDatabase != null, hidden, schemas));
            foreach (var cte in added.Ctes.Where(c => renamed.ContainsKey(c.Name!)))
            {
                notes.Add($"{_pair.ToTitle} already has a CTE {cte.Name}. The one of {_pair.FromTitle} becomes {renamed[cte.Name!]}.");
                cte.Name = renamed[cte.Name!];
            }
            CheckCtes(added, renamed);
            CheckDatabase(added, schemas);
        }
        catch (ImportException ex) { throw new MergeRefused($"{_pair.FromTitle} has SQL that LeanSQL can't read. {ex.Message}"); }

        if (_pair.OtherDatabase == null && hidden.Count > 0)
            notes.Add($"{_pair.ToTitle} has a CTE with the name {string.Join(" and ", hidden)}, so the table with that name gets the name of its " +
                      $"database ({_pair.From.Database}). If {_pair.ToTitle} goes to a different database later, change it there too.");
    }

    /// <summary>The CTEs that need a new name: old name, new name.</summary>
    private Dictionary<string, string> NewCteNames(Query added)
    {
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in added.Ctes.Select(c => c.Name!).Where(_to.Contains))
            renamed[name] = QueryMerge.Free(name, n => _to.Contains(n) || _from.Contains(n) || renamed.ContainsValue(n));
        return renamed;
    }

    /// <summary>Reads the SQL again. If an old name is still there, the query would have a different meaning.</summary>
    private void CheckCtes(Query added, IReadOnlyDictionary<string, string> renamed)
    {
        if (NamesIn(added).FirstOrDefault(n => !HasCte(added, n) && (HasCte(_pair.To, n) || renamed.ContainsKey(n))) is { } table)
            throw new MergeRefused($"{_pair.FromTitle} reads the table {table} without its schema, and {_pair.ToTitle} has a CTE with that name. " +
                                   "Rename the CTE first.");
    }

    private void CheckDatabase(Query added, IReadOnlySet<string> schemas)
    {
        if (_pair.OtherDatabase is not { } database) return;
        var ctes = added.Ctes.Select(c => c.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (DatabaseNames.FirstIn(SqlGenerator.Generate(added), ctes, schemas) is { } name)
            throw new MergeRefused($"{_pair.FromTitle} uses {name}, which depends on the database {database}. {_pair.ToTitle} runs in " +
                                   $"{_pair.To.Database}, where it would have a different meaning.");
    }

    private static IReadOnlySet<string> Read(Query q, string title)
    {
        try { return NamesIn(q); }
        catch (ImportException ex) { throw new MergeRefused($"{title} has an error. Repair it first. {ex.Message}"); }
    }

    /// <summary>The names in FROM without a schema: CTEs, #temp tables, and tables of the default schema.</summary>
    private static IReadOnlySet<string> NamesIn(Query q) =>
        StatementUses.Of(SqlImport.Parse(SqlGenerator.Generate(q))).TablesWithoutSchema.Concat(q.Ctes.Select(c => c.Name!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool HasCte(Query q, string name) => q.Ctes.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}
