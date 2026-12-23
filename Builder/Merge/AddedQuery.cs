using LeanSQL.Builder.Import;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// Prepares a query for its place in a different one. All that does not depend on the selections of the user occurs here one time: the
/// variables, the names of the CTEs, the names of the databases, and the ORDER BY. The two original queries never change. Pure.
/// </summary>
internal sealed class AddedQuery
{
    private readonly Query _from;
    private readonly Query _to;
    private readonly string _fromTitle;
    private readonly string _toTitle;
    private readonly bool _readsOtherDatabases;
    private readonly List<MergeNote> _notes = new();

    public AddedQuery(Query from, string fromTitle, Query to, string toTitle, bool readsOtherDatabases)
    {
        (_from, _fromTitle, _to, _toTitle, _readsOtherDatabases) = (from, fromTitle, to, toTitle, readsOtherDatabases);
        Ready = QueryCopy.Full(from, staysInDatabase: true).Query;
        Target = QueryCopy.Full(to, staysInDatabase: true); // a new CTE is before the first table, and it must not move the query
        WhyNot = Prepare();
    }

    /// <summary>Why the query cannot be added, in words for the user. Null if it can.</summary>
    public string? WhyNot { get; }

    /// <summary>The added query. Its first part is the SELECT to use, also if the query had more parts.</summary>
    public Query Ready { get; }

    /// <summary>A copy of the target query, with the variables of the added one.</summary>
    public QueryCopy Target { get; }

    /// <summary>The changes, in words for the user.</summary>
    public IReadOnlyList<MergeNote> Notes => _notes;

    /// <summary>The names that a new CTE or subselect cannot have.</summary>
    public IReadOnlySet<string> TakenNames { get; private set; } = new HashSet<string>();

    private string? Prepare()
    {
        var main = Ready.Parts[0];
        if (_from.IsEmpty || (main.Tables.Count == 0 && !main.IsRaw)) return $"{_fromTitle} has no tables in its main query.";

        IReadOnlySet<string> fromNames, toNames;
        try { fromNames = NamesWithoutSchema(_from); }
        catch (ImportException ex) { return $"{_fromTitle} has an error. Repair it first. {ex.Message}"; }
        try { toNames = NamesWithoutSchema(_to); }
        catch (ImportException ex) { return $"{_toTitle} has an error. Repair it first. {ex.Message}"; }

        var end = QueryEnd.Of(_from.Suffix);
        if (end.For.Length > 0) return $"{_fromTitle} ends with \u201c{end.For}\u201d. SQL Server doesn't allow that inside another query.";
        if (OtherDatabase is { } other && !_readsOtherDatabases)
            return $"{_fromTitle} runs in the database {other}, and {_toTitle} runs in {_to.Database}. A query on Azure SQL Database can't read " +
                   "from two databases.";
        if (MergeVariables.WhyNot(_from, _fromTitle, _to, _toTitle) is { } variable) return variable;

        Target.Query.DefaultDatabase ??= _from.Database; // an empty query does not have a database
        Ready.DefaultDatabase = Target.Query.Database;   // now each table on the canvas of a different database tells its database
        try
        {
            if (ChangeNames(fromNames, toNames) is { } reason) return reason;
        }
        catch (ImportException ex) { return $"{_fromTitle} has SQL that LeanSQL can't read. {ex.Message}"; }

        MergeVariables.Add(Ready, Target.Query, _notes);
        NoteDatabase();
        MakeOneSelect(end);
        if (Ready.Parts[0].RawSql is { } text && TextColumns.WhyNot(text) is { } column)
            return $"{_fromTitle} can't go into another query yet: {column}";
        TakenNames = fromNames.Concat(toNames).Concat(Ready.Ctes.Select(c => c.Name!))
            .Concat(_to.AllBlocks().Where(b => b.Role == BlockRole.Subquery).Select(b => b.Name!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return null;
    }

    // ───────────────────────────── names ─────────────────────────────

    /// <summary>The database of the added query, if the target runs in a different one.</summary>
    public string? OtherDatabase => _from.Database is { } a && _to.Database is { } b && !Same(a, b) ? a : null;

    /// <summary>
    /// Each name in FROM must have the same meaning after the merge. A CTE gets a new name if the target already has that name. A table
    /// gets the name of its database if the target runs in a different one. Returns the reason if the app is not sure of all names.
    /// </summary>
    private string? ChangeNames(IReadOnlySet<string> fromNames, IReadOnlySet<string> toNames)
    {
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cte in Ready.Ctes.Where(c => toNames.Contains(c.Name!)))
            renamed[cte.Name!] = QueryMerge.Free(cte.Name!, n => toNames.Contains(n) || fromNames.Contains(n) || renamed.ContainsValue(n));
        var hidden = fromNames.Where(n => !HasCte(_from, n) && HasCte(_to, n)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var schemas = OtherDatabase != null ? DatabaseNames.SchemasIn(SqlGenerator.Generate(_from)) : new HashSet<string>();
        SqlNames.Rewrite(Ready, new NameRules(renamed, _from.Database, OtherDatabase != null, hidden, schemas));
        foreach (var cte in Ready.Ctes.Where(c => renamed.ContainsKey(c.Name!)))
        {
            _notes.Add(new MergeNote($"{_toTitle} already has a CTE {cte.Name}. The one of {_fromTitle} becomes {renamed[cte.Name!]}."));
            cte.Name = renamed[cte.Name!];
        }

        // Read the SQL again. If a name is still there, the app would give the query a different meaning.
        var left = NamesWithoutSchema(Ready);
        if (left.FirstOrDefault(n => !HasCte(Ready, n) && (HasCte(_to, n) || renamed.ContainsKey(n))) is { } table)
            return $"{_fromTitle} reads the table {table} without its schema, and {_toTitle} has a CTE with that name. Rename the CTE first.";
        if (OtherDatabase == null && hidden.Count > 0)
            _notes.Add(new MergeNote($"{_toTitle} has a CTE with the name {string.Join(" and ", hidden)}, so the table with that name gets the " +
                                     $"name of its database ({_from.Database}). If {_toTitle} goes to a different database later, change it there too."));

        var ctes = Ready.Ctes.Select(c => c.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return OtherDatabase is { } database && DatabaseNames.FirstIn(SqlGenerator.Generate(Ready), ctes, schemas) is { } name
            ? $"{_fromTitle} uses {name}, which depends on the database {database}. {_toTitle} runs in {_to.Database}, where it would have a " +
              "different meaning."
            : null;
    }

    private void NoteDatabase()
    {
        if (OtherDatabase is { } database)
            _notes.Add(new MergeNote($"The tables of {_fromTitle} get the name of their database ({database}), because {_toTitle} runs in " +
                                     $"{_to.Database}."));
    }

    /// <summary>The names in FROM without a schema: CTEs, #temp tables, and tables of the default schema.</summary>
    private static IReadOnlySet<string> NamesWithoutSchema(Query q) =>
        StatementUses.Of(SqlImport.Parse(SqlGenerator.Generate(q))).TablesWithoutSchema.Concat(q.Ctes.Select(c => c.Name!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool HasCte(Query q, string name) => q.Ctes.Any(c => Same(c.Name!, name));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ───────────────────────────── one SELECT ─────────────────────────────

    /// <summary>
    /// A CTE or a subselect on the canvas is one SELECT without an ORDER BY. A query with more parts, or with an ORDER BY that selects the
    /// rows, becomes SQL text.
    /// </summary>
    private void MakeOneSelect(QueryEnd end)
    {
        var main = Ready.Parts[0];
        if (WriteColumns(main))
            _notes.Add(new MergeNote($"{_fromTitle} shows all columns (*), and some have the same name. Now each one gets its own name."));

        var selectsRows = end.Offset.Length > 0 ||
                          (Ready.Parts.Count == 1 && Ready.OrderBy.Count > 0 && (main.IsRaw ? QueryEnd.HasTop(main.RawSql!) : main.UseTop));
        if (Ready.OrderBy.Count > 0 && !selectsRows)
        {
            Ready.OrderBy.Clear();
            _notes.Add(new MergeNote($"The sort of {_fromTitle} is left out. SQL Server doesn't allow ORDER BY in a CTE, subselect or UNION part " +
                                     $"without TOP. Sort in {_toTitle} instead.", IsWarning: true));
        }
        if (end.Option.Length > 0)
            _notes.Add(new MergeNote($"{end.Option} is left out, because it can only be at the end of the full query.", IsWarning: true));

        if (Ready.Parts.Count == 1 && !selectsRows) return;
        var why = Ready.Parts.Count > 1
            ? $"it has {Ready.Parts.Count} parts joined with {string.Join(" and ", Ready.SetOps.Select(SqlGenerator.SetOperatorText).Distinct())}"
            : end.Offset.Length > 0 ? "it uses OFFSET" : "it uses TOP together with ORDER BY";
        KeepAsText(main, SqlGenerator.Body(Ready, end.Offset), why);
        _notes.Add(new MergeNote($"{_fromTitle} is added as SQL text, because {why}. You can edit it as SQL, but not in the canvas view."));
    }

    private static void KeepAsText(QueryBlock block, string sql, string why)
    {
        var columns = block.HasAllColumns ? block.ResultColumns() : null; // before its sources go
        block.Tables.Clear();
        block.Joins.Clear();
        block.Outputs.Clear();
        block.Filters.Clear();
        block.GroupFilters.Clear();
        (block.Distinct, block.UseTop) = (false, false);
        (block.RawSql, block.RawReason, block.RawColumns) = (sql, why, columns);
    }

    /// <summary>
    /// SELECT * is not permitted in a CTE if two columns have the same name. Then each column gets a tick, and the SQL gives it its own
    /// name. Returns true if the method did this.
    /// </summary>
    internal static bool WriteColumns(QueryBlock block)
    {
        if (block.IsRaw || block.Outputs.Count > 0 || !block.HasAllColumns) return false;
        var columns = block.AllColumns().ToList();
        if (columns.Select(c => c.Column).Distinct(StringComparer.OrdinalIgnoreCase).Count() == columns.Count) return false;
        block.Outputs.AddRange(columns.Select(c => new OutputColumn { Ref = c }));
        return true;
    }
}
