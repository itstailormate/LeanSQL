namespace LeanSQL.Builder;

public enum SetOperator { UnionAll, Union, Except, Intersect }

/// <summary>One ORDER BY item: an output column of the first part, or a source column.</summary>
public sealed class SortItem
{
    public OutputColumn? Output { get; set; }
    public ColumnRef? Column { get; set; }

    /// <summary>A sort expression, kept as the import found it. If this is set, Output and Column have no function.</summary>
    public string? Raw { get; set; }
    public bool Descending { get; set; }
}

/// <summary>Why a sort had to go.</summary>
public enum SortLoss { ColumnGone, MoreParts, Grouped, Distinct }

/// <summary>A sort that the query cannot keep, with the name that the user knows.</summary>
public sealed record LostSort(string Name, SortLoss Reason);

/// <summary>
/// The result of an edit of a call. <paramref name="Removed"/> is the number of items that used columns that the call does not
/// have now. <paramref name="Broken"/> has the calls that still read such a column.
/// </summary>
public sealed record CallChange(int Removed, IReadOnlyList<BuilderTable> Broken);

/// <summary>
/// The full statement: CTEs (WITH), one or more parts joined with UNION, EXCEPT or INTERSECT,
/// and the ORDER BY of the result. Subqueries are attached to the blocks that use them.
/// </summary>
public sealed class Query
{
    private int _subqueryCounter;

    public Query() => Parts.Add(Create(BlockRole.Part, null, null));

    public List<QueryBlock> Ctes { get; } = new();
    public List<QueryBlock> Parts { get; } = new();

    /// <summary>SetOps[i] joins Parts[i] and Parts[i + 1].</summary>
    public List<SetOperator> SetOps { get; } = new();

    public List<SortItem> OrderBy { get; } = new();

    /// <summary>The variables, declared before the query.</summary>
    public VariableList Variables { get; } = new();

    /// <summary>The TOP value of a block that does not have its own value. The tab sets it from the settings.</summary>
    public string DefaultTop { get; set; } = "100";

    /// <summary>The text after ORDER BY, kept as written: OFFSET … FETCH, FOR XML / JSON, OPTION (…).</summary>
    public string Suffix { get; set; } = "";

    /// <summary>Something changed in a block.</summary>
    public event EventHandler? Changed;

    /// <summary>A change removed sorts. It occurs before <see cref="Changed"/>.</summary>
    public event Action<IReadOnlyList<LostSort>>? SortsLost;

    public void NotifyChanged()
    {
        if (PruneSorts() is { Count: > 0 } lost) SortsLost?.Invoke(lost);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private QueryBlock Create(BlockRole role, string? name, QueryBlock? parent)
    {
        var block = new QueryBlock(this, role, name, parent);
        block.Changed += (_, _) => NotifyChanged();
        return block;
    }

    // ───────────────────────────── blocks ─────────────────────────────

    public QueryBlock AddCte()
    {
        var name = "Cte1";
        for (var n = 2; Ctes.Any(c => c.Name.IsSameName(name)); n++) name = $"Cte{n}";
        var cte = Create(BlockRole.Cte, name, null);
        Ctes.Add(cte);
        NotifyChanged();
        return cte;
    }

    public QueryBlock AddPart()
    {
        var part = Create(BlockRole.Part, null, null);
        Parts.Add(part);
        SetOps.Add(SetOperator.UnionAll);
        NotifyChanged();
        return part;
    }

    /// <summary>A new subquery of <paramref name="parent"/>. The caller adds it as a source or to a filter.</summary>
    public QueryBlock NewSubquery(QueryBlock parent) => Create(BlockRole.Subquery, $"Subselect{++_subqueryCounter}", parent);

    /// <summary>The next subselect does not get a name that <paramref name="other"/> uses.</summary>
    internal void SkipSubselectNamesOf(Query other) => _subqueryCounter = Math.Max(_subqueryCounter, other._subqueryCounter);

    /// <summary>Removes a source of <paramref name="block"/>, and the calls that read from it.</summary>
    public SourceRemoval RemoveSource(QueryBlock block, BuilderTable source) => RemoveSources(new[] { new RemovedSource(block, source) });

    /// <summary>Removes a subselect and the source box or WHERE filter that uses it.</summary>
    public SourceRemoval RemoveSubquery(QueryBlock sub)
    {
        var removal = RemoveSources(SourcesOf(sub));
        if (sub.Parent?.Filters.RemoveAll(f => f is SubqueryCondition s && s.Subquery == sub) > 0) NotifyChanged();
        return removal;
    }

    /// <summary>Removes a CTE and all sources that read from it.</summary>
    public SourceRemoval RemoveCte(QueryBlock cte)
    {
        var removal = RemoveSources(SourcesOf(cte));
        Ctes.Remove(cte);
        NotifyChanged();
        return removal;
    }

    /// <summary>The sources that read from a CTE or a subselect.</summary>
    private IReadOnlyList<RemovedSource> SourcesOf(QueryBlock used) =>
        AllBlocks().SelectMany(b => b.Tables.Where(t => t.Block == used).Select(t => new RemovedSource(b, t))).ToList();

    private static SourceRemoval RemoveSources(IReadOnlyList<RemovedSource> sources) =>
        new(sources, sources.SelectMany(s => s.Block.RemoveTable(s.Source)).ToList());

    /// <summary>
    /// Changes a call. The ticks, filters, joins and sorts on columns that still exist stay. The other ones go. If the app does not
    /// know the columns, all of them stay.
    /// </summary>
    public CallChange UpdateApply(QueryBlock block, BuilderTable table, ApplyKind kind, SourceCall call, SourceColumns columns)
    {
        table.Apply = kind;
        table.SetCall(call, columns);
        bool IsGone(ColumnRef c) => c.Table == table && table.Lacks(c.Column);

        var removed = block.RemoveUses(IsGone) + PruneSorts().Count; // the message of the edit counts the sorts, thus there is no event
        block.NotifyChanged();
        return new CallChange(removed, block.Tables.Where(t => t.Call?.Parts.Any(p => p.Column is { } c && IsGone(c)) == true).ToList());
    }

    public void RemovePart(QueryBlock part)
    {
        var i = Parts.IndexOf(part);
        if (i < 0 || Parts.Count <= 1) return;
        Parts.RemoveAt(i);
        SetOps.RemoveAt(Math.Max(0, i - 1));
        NotifyChanged();
    }

    public bool UsesCte(QueryBlock cte) => AllBlocks().Any(b => b.Tables.Any(t => t.Block == cte));

    /// <summary>Changes the name of a CTE or a subquery. Each CTE name must be unique.</summary>
    public bool Rename(QueryBlock block, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || block.Role == BlockRole.Part) return false;
        if (block.Role == BlockRole.Cte && Ctes.Any(c => c != block && c.Name.IsSameName(name))) return false;
        block.Name = name;
        NotifyChanged();
        return true;
    }

    /// <summary>All blocks: CTEs, parts, and the subqueries in them.</summary>
    public IEnumerable<QueryBlock> AllBlocks() => Ctes.Concat(Parts).SelectMany(WithSubqueries);

    private static IEnumerable<QueryBlock> WithSubqueries(QueryBlock block) =>
        new[] { block }.Concat(block.Subqueries().SelectMany(WithSubqueries));

    public static QueryBlock TopLevel(QueryBlock block)
    {
        while (block.Parent != null) block = block.Parent;
        return block;
    }

    /// <summary>The CTEs that a block can read from. The result can read all CTEs. A CTE can read only the CTEs before it.</summary>
    public IReadOnlyList<QueryBlock> CtesUsableIn(QueryBlock block)
    {
        var top = TopLevel(block);
        return top.Role == BlockRole.Cte ? Ctes.Take(Ctes.IndexOf(top)).ToList() : Ctes.ToList();
    }

    public string Label(QueryBlock block) => block.Role switch
    {
        BlockRole.Part => Parts.Count > 1 ? $"Part {Parts.IndexOf(block) + 1}" : "Main query",
        _ => block.Name ?? "Subselect"
    };

    // ───────────────────────────── whole statement ─────────────────────────────

    /// <summary>
    /// The database where the query runs. This is the database of the first table (other tables get three-part names).
    /// If there is no table, or if <see cref="StaysInDatabase"/> is true, this is <see cref="DefaultDatabase"/>.
    /// </summary>
    public string? Database => StaysInDatabase ? DefaultDatabase :
        AllBlocks().SelectMany(b => b.Tables).FirstOrDefault(t => t.Kind == SourceKind.Table)?.Database ?? DefaultDatabase;

    /// <summary>The database of the query tab at the time of the import.</summary>
    public string? DefaultDatabase { get; set; }

    /// <summary>
    /// True for an imported query. It runs in the database where the user opened it, also if its first table is in a different one.
    /// Text that the builder does not change (a call, a kept SELECT, an expression) can have names without a database.
    /// </summary>
    public bool StaysInDatabase { get; init; }

    /// <summary>An empty query with the same settings. The next subselect does not get a name that this query uses.</summary>
    internal Query EmptyCopy(bool staysInDatabase) => new()
    {
        StaysInDatabase = staysInDatabase,
        DefaultDatabase = staysInDatabase ? Database : DefaultDatabase,
        DefaultTop = DefaultTop,
        _subqueryCounter = _subqueryCounter
    };

    /// <summary>
    /// Moves the query to a different database (the Database dropdown on the toolbar). All tables of the old database
    /// move with it. Tables of a third database keep their three-part names.
    /// </summary>
    public void MoveTo(string database)
    {
        var from = Database;
        foreach (var table in AllBlocks().SelectMany(b => b.Tables).Where(t => t.Kind == SourceKind.Table))
            if (from == null || table.Database.IsSameName(from))
                table.Database = database;
        DefaultDatabase = database;
        NotifyChanged();
    }

    public bool IsEmpty => AllBlocks().All(b => b.Tables.Count == 0 && !b.IsRaw);

    /// <summary>
    /// You can sort by a source column (not an output column) only if there is one part, with no grouping and no
    /// DISTINCT.
    /// </summary>
    public bool AllowsColumnSort => Parts.Count == 1 && !Parts[0].IsGrouped && !Parts[0].Distinct;

    /// <summary>Removes the sort items whose column is not there or is not permitted. Returns them.</summary>
    private IReadOnlyList<LostSort> PruneSorts()
    {
        var lost = new List<LostSort>();
        foreach (var sort in OrderBy.Where(s => s.Raw == null).ToList())
        {
            if (PlaceOf(sort) is { } place)
            {
                (sort.Output, sort.Column) = place;
                continue;
            }
            lost.Add(new LostSort(NameOf(sort), ReasonFor(sort)));
            OrderBy.Remove(sort);
        }
        return lost;
    }

    /// <summary>
    /// What the query can sort by: an output, or a source column. The two give the same sequence. Thus, if only one of them is permitted, it
    /// is that one. Null if the query cannot have the sort.
    /// </summary>
    private (OutputColumn? Output, ColumnRef? Column)? PlaceOf(SortItem sort)
    {
        var outputs = Parts[0].Outputs;
        if (sort.Output is { } output)
            return outputs.Contains(output) ? (output, null)
                : AllowsColumnSort && output.IsPlainColumn && HasSource(output.Ref) ? (null, output.Ref)
                : null;
        if (!HasSource(sort.Column)) return null;
        if (AllowsColumnSort) return (null, sort.Column);
        return outputs.FirstOrDefault(o => o.IsPlainColumn && o.Ref == sort.Column) is { } same ? (same, null) : null;
    }

    private bool HasSource(ColumnRef? column) => column != null && Parts[0].Tables.Contains(column.Table) && !column.Table.Lacks(column.Column);

    private SortLoss ReasonFor(SortItem sort) =>
        !HasSource(sort.Output is { } output ? output.IsPlainColumn ? output.Ref : null : sort.Column) ? SortLoss.ColumnGone
        : Parts.Count > 1 ? SortLoss.MoreParts
        : Parts[0].IsGrouped ? SortLoss.Grouped
        : SortLoss.Distinct;

    /// <summary>The name in the sort list: "Created" for an output, "o.Created" for a source column.</summary>
    private static string NameOf(SortItem sort) => sort.Output switch
    {
        null => sort.Column?.ToString() ?? "",
        { Alias: { } alias } when alias.Trim().Length > 0 => alias.Trim(),
        { Ref: { } column, Agg: var agg } => agg == Aggregate.None ? column.Column : $"{agg}_{column.Column}",
        _ => "a calculated column"
    };
}
