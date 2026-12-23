using LeanSQL.Builder.Import;

namespace LeanSQL.Builder.Merge;

/// <summary>A change that the merge makes, in words for the user. A warning can change the rows or needs a decision.</summary>
public sealed record MergeNote(string Text, bool IsWarning = false);

/// <summary>A condition of the join: a column of the added query equals a column of the target.</summary>
public sealed record JoinPair(string Column, ColumnRef Target);

/// <summary>What the added query becomes.</summary>
public enum MergeKind { Cte, Subselect }

/// <summary>The selections of the user.</summary>
/// <param name="Target">The block of the target query that gets the box.</param>
/// <param name="Name">The name of the new CTE or subselect.</param>
/// <param name="Show">The columns of the added query that the target shows.</param>
public sealed record MergeChoices(MergeKind Kind, QueryBlock Target, string Name, JoinKind Join, IReadOnlyList<JoinPair> Pairs,
    IReadOnlyList<string> Show);

/// <summary>The merged query, and the box of the added query in it.</summary>
public sealed record MergeResult(Query Query, QueryBlock Block, BuilderTable Box, IReadOnlyList<MergeNote> Notes);

/// <summary>
/// Uses a query in a different one, as a CTE or a subselect. The merge operates on copies. Thus, the two queries never change, and the
/// SQL that the window shows is the SQL that the user gets. Pure.
/// </summary>
public sealed class QueryMerge
{
    private const int MaxNameLength = 128;

    private readonly Query _from;
    private readonly Query _to;
    private readonly string _fromTitle;
    private readonly string _toTitle;
    private readonly QueryBlock _main; // the first part of a copy of the added query, with a name for each column
    private readonly bool _wroteColumns; // it had SELECT * with names that occur more than one time
    private IReadOnlySet<string> _fromNames = new HashSet<string>(); // the names in FROM without a schema: CTEs, and tables of the default schema
    private IReadOnlySet<string> _toNames = new HashSet<string>();
    private readonly bool _readsOtherDatabases;

    /// <param name="to">The query that gets the other one. It can be empty.</param>
    /// <param name="readsOtherDatabases">False for Azure SQL Database, which has no names such as SalesDb.dbo.Orders.</param>
    public QueryMerge(Query from, string fromTitle, Query to, string toTitle, bool readsOtherDatabases = true)
    {
        (_from, _fromTitle, _to, _toTitle, _readsOtherDatabases) = (from, fromTitle, to, toTitle, readsOtherDatabases);
        _main = QueryCopy.Of(from).Parts[0];
        _wroteColumns = WriteColumns(_main);
        Columns = _main.ResultColumns();
        Targets = to.AllBlocks().Where(b => !b.IsRaw).ToList();
        WhyNot = Reason();
    }

    /// <summary>Why the query cannot be added, in words for the user. Null if it can.</summary>
    public string? WhyNot { get; }

    /// <summary>The columns of the added query. Empty if the app does not know them.</summary>
    public IReadOnlyList<BuilderColumn> Columns { get; }

    /// <summary>The blocks of the target that can get the box. A SELECT that is kept as written cannot.</summary>
    public IReadOnlyList<QueryBlock> Targets { get; }

    // ───────────────────────────── can it be added ─────────────────────────────

    private string? Reason()
    {
        if (_from.IsEmpty || (_main.Tables.Count == 0 && !_main.IsRaw)) return $"{_fromTitle} has no tables in its main query.";
        if (Targets.Count == 0) return $"All parts of {_toTitle} are kept as SQL, so there is no canvas for the box.";
        try { _fromNames = NamesWithoutSchema(_from); }
        catch (ImportException ex) { return $"{_fromTitle} has an error. Repair it first. {ex.Message}"; }
        try { _toNames = NamesWithoutSchema(_to); }
        catch (ImportException ex) { return $"{_toTitle} has an error. Repair it first. {ex.Message}"; }

        if (SuffixReason() is { } suffix) return suffix;
        if (_from.Parts.Count > 1) return NotYet($"it has {_from.Parts.Count} parts joined with UNION, EXCEPT or INTERSECT");
        if (_from.OrderBy.Count > 0 && _main.UseTop) return NotYet("it uses TOP together with ORDER BY");
        if (_from.OrderBy.Count > 0 && _main.IsRaw) return NotYet("it is kept as SQL and has an ORDER BY");
        if (DatabaseReason() is { } database) return database;
        return MergeVariables.WhyNot(_from, _fromTitle, _to, _toTitle) ?? NameReason();
    }

    /// <summary>The database of the added query, if the target runs in a different one.</summary>
    private string? OtherDatabase => _from.Database is { } a && _to.Database is { } b && !Same(a, b) ? a : null;

    private string? DatabaseReason()
    {
        if (OtherDatabase is not { } database) return null;
        if (!_readsOtherDatabases)
            return $"{_fromTitle} runs in the database {database}, and {_toTitle} runs in {_to.Database}. A query on Azure SQL Database can't read " +
                   "from two databases.";

        // With the database of the target, each table on the canvas gets the name of its database. A name without one is in typed SQL.
        var there = QueryCopy.Full(_from, staysInDatabase: true).Query;
        there.DefaultDatabase = _to.Database;
        var ctes = _from.Ctes.Select(c => c.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return DatabaseNames.FirstIn(SqlGenerator.Generate(there), ctes) is { } name
            ? NotYet($"it runs in the database {database}, and a part that is kept as SQL uses {name} without the name of the database")
            : null;
    }

    private string? SuffixReason()
    {
        var suffix = _from.Suffix.TrimStart();
        if (suffix.Length == 0 || IsOption(suffix)) return null;
        if (suffix.StartsWith("OFFSET", StringComparison.OrdinalIgnoreCase)) return NotYet("it uses OFFSET");
        return $"{_fromTitle} ends with \u201c{suffix.Split('\n')[0].Trim()}\u201d. SQL Server does not permit that inside a different query.";
    }

    private static bool IsOption(string suffix) => suffix.TrimStart().StartsWith("OPTION", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A name in FROM must have the same meaning after the merge. The app changes the name of a CTE in the boxes, but not in SQL that the
    /// user typed.
    /// </summary>
    private string? NameReason()
    {
        var ctes = _from.Ctes.Select(c => c.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_fromNames.FirstOrDefault(n => !ctes.Contains(n) && HasCte(_to, n)) is { } table)
            return $"{_fromTitle} reads the table {table} without its schema, and {_toTitle} has a CTE with that name. Rename the CTE first.";

        var clashes = ctes.Where(c => _toNames.Contains(c)).ToList();
        if (clashes.Count == 0) return null;
        var renamed = QueryCopy.Of(_from);
        for (var i = 0; i < renamed.Ctes.Count; i++) renamed.Ctes[i].Name = $"\u00a7{i}"; // names that no query has
        var left = NamesWithoutSchema(renamed);
        return clashes.FirstOrDefault(c => left.Contains(c)) is { } name
            ? NotYet($"a part that is kept as SQL uses the CTE {name}, and {_toTitle} also has a CTE {name}")
            : null;
    }

    private string NotYet(string why) => $"{_fromTitle} can't be added yet, because {why}. A later version of LeanSQL adds this.";

    private static IReadOnlySet<string> NamesWithoutSchema(Query q) =>
        StatementUses.Of(SqlImport.Parse(SqlGenerator.Generate(q))).TablesWithoutSchema.Concat(q.Ctes.Select(c => c.Name!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // ───────────────────────────── the choices ─────────────────────────────

    /// <summary>What is wrong with the name of the new CTE or subselect. Null if there is nothing wrong.</summary>
    public string? NameProblem(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Type a name.";
        if (name.Length > MaxNameLength) return $"Use {MaxNameLength} characters or fewer.";
        var isUsed = _fromNames.Contains(name) || _toNames.Contains(name) ||
                     _to.AllBlocks().Any(b => b.Role == BlockRole.Subquery && Same(b.Name!, name));
        return isUsed ? $"{name} is already used. Type a different name." : null;
    }

    /// <summary>A free name: the title of the query without spaces.</summary>
    public string SuggestedName() => Free(string.Concat(_fromTitle.Where(char.IsLetterOrDigit)), n => NameProblem(n) != null);

    /// <summary>The columns that belong together, as far as their names and types tell it.</summary>
    public IReadOnlyList<JoinPair> SuggestedPairs(QueryBlock target) => JoinSuggestion.For(_main, target);

    /// <summary>The reason why more columns would break the target block. Null if it can get more columns.</summary>
    public string? FixedColumns(QueryBlock target) =>
        target.Role == BlockRole.Part && _to.Parts.Count > 1 ? "the parts of a UNION need the same number of columns"
        : target.ColumnList != null ? "its column names are listed after its name"
        : target.Parent?.Filters.Any(f => f is SubqueryCondition { Column: not null } s && s.Subquery == target) == true
            ? "a subselect for IN returns one column"
        : null;

    // ───────────────────────────── the merge ─────────────────────────────

    /// <summary>The target query with the added one. Call this only if <see cref="WhyNot"/> and <see cref="NameProblem"/> are null.</summary>
    public MergeResult Apply(MergeChoices choices)
    {
        var notes = new List<MergeNote>();
        var target = QueryCopy.Full(_to, staysInDatabase: true); // a new CTE is before the first table, and it must not move the query
        var to = target.Query;
        to.DefaultDatabase ??= _from.Database; // an empty query does not have a database
        var from = QueryCopy.Of(_from);
        var name = choices.Name.Trim();

        MergeVariables.Add(from, to, notes);
        RenameCtes(from, name, notes);
        if (from.OrderBy.Count > 0)
            notes.Add(new MergeNote($"The sort of {_fromTitle} is left out. SQL Server doesn't allow ORDER BY in a CTE or subselect without TOP. " +
                                    $"Sort in {_toTitle} instead.", IsWarning: true));
        if (IsOption(from.Suffix))
            notes.Add(new MergeNote($"{from.Suffix.Trim()} is left out, because it can only be at the end of the full query.", IsWarning: true));
        if (_wroteColumns)
        {
            WriteColumns(from.Parts[0]);
            notes.Add(new MergeNote($"{_fromTitle} shows all columns (*), and some have the same name. Now each one gets its own name."));
        }
        if (OtherDatabase is { } database)
            notes.Add(new MergeNote($"The tables of {_fromTitle} get the name of their database ({database}), because {_toTitle} runs in " +
                                    $"{_to.Database}."));

        var block = target.BlockOf(choices.Target);
        var top = Query.TopLevel(block);
        var position = top.Role == BlockRole.Cte ? to.Ctes.IndexOf(top) : to.Ctes.Count;
        var source = choices.Kind == MergeKind.Cte
            ? QueryCopy.AddAsCte(from, to, name, position)
            : QueryCopy.AddAsSubselect(from, to, block, name, position);
        var box = AddBox(to, block, source, choices, target, notes);
        return new MergeResult(to, block, box, notes);
    }

    private void RenameCtes(Query from, string newName, List<MergeNote> notes)
    {
        foreach (var cte in from.Ctes.Where(c => _toNames.Contains(c.Name!)))
        {
            var old = cte.Name!;
            cte.Name = Free(old, n => Same(n, newName) || _toNames.Contains(n) || _fromNames.Contains(n) || HasCte(from, n));
            notes.Add(new MergeNote($"{_toTitle} already has a CTE {old}. The one of {_fromTitle} becomes {cte.Name}."));
        }
    }

    private BuilderTable AddBox(Query to, QueryBlock block, QueryBlock source, MergeChoices choices, QueryCopy target, List<MergeNote> notes)
    {
        var hadSources = block.Tables.Count > 0;
        var groups = block.IsGrouped || block.Distinct;
        var show = ShownColumns(to, block, choices, hadSources, notes);

        var box = block.AddSource(source,
            hadSources ? block.Tables.Max(t => t.X) + CanvasLayout.BoxWidth + CanvasLayout.ColumnGap : CanvasLayout.Margin,
            hadSources ? block.Tables.Min(t => t.Y) : CanvasLayout.Margin);
        block.Outputs.AddRange(show.Select(column => new OutputColumn { Ref = new ColumnRef(box, column) }));
        if (show.Count > 0 && groups)
            notes.Add(new MergeNote($"{to.Label(block)} groups its rows or removes duplicates. The new columns take part in that, so the number of " +
                                    "rows can change.", IsWarning: true));

        // The columns can belong to more than one table. Each table gets its own join, and the SQL puts all of them in one ON clause.
        foreach (var pairs in choices.Pairs.GroupBy(p => target.ColumnOf(p.Target).Table))
            block.SetJoin(new Join
            {
                First = pairs.Key,
                Second = box,
                Kind = choices.Join,
                Conditions = pairs.Select(p => new ColumnCondition { Left = new ColumnRef(box, p.Column), RightColumn = target.ColumnOf(p.Target) })
                    .ToList<Condition>()
            });
        NoteOnRows(to, block, choices, hadSources, notes);
        return box;
    }

    private void NoteOnRows(Query to, QueryBlock block, MergeChoices choices, bool hadSources, List<MergeNote> notes)
    {
        if (!hadSources) return;
        if (choices.Pairs.Count == 0)
            notes.Add(new MergeNote($"There is no join, so each row of {to.Label(block)} is combined with each row of {choices.Name.Trim()}. " +
                                    "Add a join here or on the canvas.", IsWarning: true));
        else if (!JoinSuggestion.IsUnique(_main, choices.Pairs.Select(p => p.Column)))
        {
            var columns = string.Join(" and ", choices.Pairs.Select(p => p.Column));
            notes.Add(new MergeNote($"If {choices.Name.Trim()} has more than one row for the same {columns}, rows of {to.Label(block)} repeat.",
                IsWarning: true));
        }
    }

    /// <summary>
    /// The columns to show. A block without ticks shows all columns. With only the new ticks it would lose its own columns, so they get
    /// ticks first.
    /// </summary>
    private IReadOnlyList<string> ShownColumns(Query to, QueryBlock block, MergeChoices choices, bool hadSources, List<MergeNote> notes)
    {
        if (choices.Show.Count == 0) return choices.Show;
        if (FixedColumns(choices.Target) is { } reason)
            notes.Add(new MergeNote($"{to.Label(block)} gets more columns, but {reason}. SQL Server gives an error.", IsWarning: true));
        if (block.Outputs.Count > 0 || !hadSources) return choices.Show;
        if (!block.HasAllColumns)
        {
            notes.Add(new MergeNote($"{to.Label(block)} shows all columns (*), and LeanSQL doesn't know all of them. So the new columns are " +
                                    "part of the * too, without ticks."));
            return Array.Empty<string>();
        }
        block.Outputs.AddRange(block.AllColumns().Select(c => new OutputColumn { Ref = c }));
        notes.Add(new MergeNote($"{to.Label(block)} shows all columns (*). They get ticks now, so that you can add the new ones."));
        return choices.Show;
    }

    /// <summary>
    /// SELECT * is not permitted in a CTE if two columns have the same name. Then each column gets a tick, and the SQL gives it its own
    /// name. Returns true if the method did this.
    /// </summary>
    private static bool WriteColumns(QueryBlock block)
    {
        if (block.IsRaw || block.Outputs.Count > 0 || !block.HasAllColumns) return false;
        var columns = block.AllColumns().ToList();
        if (columns.Select(c => c.Column).Distinct(StringComparer.OrdinalIgnoreCase).Count() == columns.Count) return false;
        block.Outputs.AddRange(columns.Select(c => new OutputColumn { Ref = c }));
        return true;
    }

    // ───────────────────────────── names ─────────────────────────────

    /// <summary>The name, or the name with the first number that makes it free.</summary>
    internal static string Free(string name, Func<string, bool> isTaken)
    {
        if (!isTaken(name)) return name;
        for (var n = 2; ; n++)
            if (!isTaken($"{name}{n}")) return $"{name}{n}";
    }

    private static bool HasCte(Query q, string name) => q.Ctes.Any(c => Same(c.Name!, name));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
