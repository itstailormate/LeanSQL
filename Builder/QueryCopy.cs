namespace LeanSQL.Builder;

/// <summary>
/// Copies a query, or one block with the items that it needs. The copy has its own blocks and sources. Thus, a change in one of
/// the two queries never changes the other one. Pure.
/// </summary>
public sealed class QueryCopy
{
    private readonly Query _to;
    private readonly HashSet<string> _takenNames; // of the subselects that the target has
    private readonly Dictionary<QueryBlock, QueryBlock> _blocks = new();
    private readonly Dictionary<BuilderTable, BuilderTable> _tables = new();
    private readonly Dictionary<OutputColumn, OutputColumn> _outputs = new();

    private QueryCopy(Query to)
    {
        _to = to;
        _takenNames = to.AllBlocks().Where(b => b.Role == BlockRole.Subquery).Select(b => b.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The copy.</summary>
    public Query Query => _to;

    /// <summary>The block of the copy for a block of the original.</summary>
    public QueryBlock BlockOf(QueryBlock original) => _blocks[original];

    /// <summary>The column of the copy for a column of the original.</summary>
    public ColumnRef ColumnOf(ColumnRef original) => Map(original);

    /// <summary>The full query, with the positions of its boxes.</summary>
    public static Query Of(Query from) => Full(from, from.StaysInDatabase).Query;

    /// <summary>The full query, and where its blocks and columns went.</summary>
    /// <param name="staysInDatabase">True: the copy runs in the database of the original, also if its first table changes.</param>
    public static QueryCopy Full(Query from, bool staysInDatabase)
    {
        var to = from.EmptyCopy(staysInDatabase);
        var copy = new QueryCopy(to);
        copy.AddCtes(from.Ctes);
        copy.AddBlock(from.Parts[0], to.Parts[0]);
        foreach (var part in from.Parts.Skip(1)) copy.AddBlock(part, to.AddPart());
        copy.Fill();

        for (var i = 0; i < from.SetOps.Count; i++) to.SetOps[i] = from.SetOps[i];
        to.OrderBy.AddRange(from.OrderBy.Select(copy.Map));
        to.Suffix = from.Suffix;
        to.Variables.CopyFrom(from.Variables);
        return copy;
    }

    /// <summary>
    /// Adds the first part of <paramref name="from"/> to a different query as a CTE, with the CTEs that it reads before it. The
    /// variables, the ORDER BY and the text after it do not come along. The names must be free.
    /// </summary>
    /// <param name="position">The position of the first new CTE in the list of CTEs.</param>
    internal static QueryBlock AddAsCte(Query from, Query to, string name, int position) => AddMain(from, to, to.AddCte, name, position);

    /// <summary>The same as <see cref="AddAsCte"/>, but the first part becomes a subselect of <paramref name="parent"/>.</summary>
    internal static QueryBlock AddAsSubselect(Query from, Query to, QueryBlock parent, string name, int position) =>
        AddMain(from, to, () => to.NewSubquery(parent), name, position);

    /// <summary>The same as <see cref="AddAsCte"/>, but the first part becomes the last part of the result.</summary>
    internal static QueryBlock AddAsPart(Query from, Query to) => AddMain(from, to, to.AddPart, name: null, to.Ctes.Count);

    private static QueryBlock AddMain(Query from, Query to, Func<QueryBlock> newBlock, string? name, int position)
    {
        var before = to.Ctes.Count;
        var copy = new QueryCopy(to);
        copy.AddCtes(from.Ctes);
        var block = newBlock(); // after the CTEs that it reads
        copy.AddBlock(from.Parts[0], block);
        copy.Fill();
        if (name != null) block.Name = name;

        var added = to.Ctes.Skip(before).ToList();
        to.Ctes.RemoveRange(before, added.Count);
        to.Ctes.InsertRange(position, added);
        return block;
    }

    /// <summary>
    /// A CTE, a subselect or a part of a UNION as its own query, with the variables and the CTEs that it needs. First, make sure that
    /// <see cref="Isolation.WhyNot"/> gives no reason.
    /// </summary>
    public static Query OfBlock(Query from, QueryBlock block)
    {
        // The new query runs in the database of the full query, because kept SQL can have names without a database.
        var to = from.EmptyCopy(staysInDatabase: true);
        var copy = new QueryCopy(to);
        var ctes = Isolation.CtesReadBy(from, block);
        if (NeedsItsName(from, block))
        {
            copy.AddCtes(ctes.Append(block).ToList());
            to.Parts[0].AddSource(copy._blocks[block], CanvasLayout.Margin, CanvasLayout.Margin);
        }
        else
        {
            copy.AddCtes(ctes);
            copy.AddBlock(block, to.Parts[0]);
        }
        copy.Fill();
        to.Variables.CopyFrom(from.Variables);
        return to;
    }

    /// <summary>
    /// True for a CTE that is not correct as a plain SELECT: it has column names after its name, or it reads itself. Such a CTE stays
    /// a CTE, and the main query reads it.
    /// </summary>
    private static bool NeedsItsName(Query q, QueryBlock block) =>
        block.Role == BlockRole.Cte && (block.ColumnList != null || Isolation.ReadsItself(q, block));

    // ───────────────────────────── blocks and sources ─────────────────────────────

    private void AddCtes(IReadOnlyList<QueryBlock> ctes)
    {
        foreach (var cte in ctes) _blocks[cte] = _to.AddCte();
        foreach (var cte in ctes) AddBlock(cte, _blocks[cte]);
    }

    /// <summary>
    /// Adds a block, its subselects and all their sources. <see cref="Fill"/> adds the other items, because they can refer to the
    /// sources of a different block.
    /// </summary>
    private void AddBlock(QueryBlock from, QueryBlock to)
    {
        _blocks[from] = to;
        // A part has no name. A subselect keeps its new name if the target already has one with the old name.
        if (from.Name is { } name && to.Role != BlockRole.Part && !(to.Role == BlockRole.Subquery && _takenNames.Contains(name))) to.Name = name;
        foreach (var sub in from.Subqueries()) AddBlock(sub, _to.NewSubquery(to));
        foreach (var table in from.Tables)
        {
            _tables[table] = table.CopyReading(table.Block is { } own ? _blocks[own] : null);
            to.Tables.Add(_tables[table]);
        }
    }

    private void Fill()
    {
        foreach (var table in _tables.Values) table.MapCall(Map);
        foreach (var (from, to) in _blocks)
        {
            to.CopyOptions(from);
            to.Joins.AddRange(from.Joins.Select(Map));
            to.Outputs.AddRange(from.Outputs.Select(Map));
            to.Filters.AddRange(from.Filters.Select(Map));
            to.GroupFilters.AddRange(from.GroupFilters.Select(Map));
        }
    }

    // ───────────────────────────── the items of a block ─────────────────────────────

    private ColumnRef Map(ColumnRef column) => new(_tables[column.Table], column.Column);

    private ColumnRef? MapOrNull(ColumnRef? column) => column == null ? null : Map(column);

    private Join Map(Join join) => new()
    {
        First = _tables[join.First],
        Second = _tables[join.Second],
        Kind = join.Kind,
        Conditions = join.Conditions.Select(Map).ToList()
    };

    private Condition Map(Condition condition) => condition switch
    {
        ColumnCondition c => Map(c),
        SubqueryCondition s => new SubqueryCondition
        {
            Connector = s.Connector, Column = MapOrNull(s.Column), Not = s.Not, Subquery = _blocks[s.Subquery]
        },
        _ => condition.Clone()
    };

    private ColumnCondition Map(ColumnCondition condition)
    {
        var copy = condition.Clone();
        copy.Left = Map(condition.Left);
        copy.RightColumn = MapOrNull(condition.RightColumn);
        return copy;
    }

    private OutputColumn Map(OutputColumn output) => _outputs[output] = new OutputColumn
    {
        Ref = MapOrNull(output.Ref),
        Case = output.Case is { } choice ? Map(choice) : null,
        Expression = output.Expression,
        Agg = output.Agg,
        Steps = output.Steps.Select(s => s.Clone()).ToList(),
        Alias = output.Alias
    };

    private CaseExpression Map(CaseExpression choice) => new()
    {
        Legs = choice.Legs.Select(l => new CaseLeg { When = l.When.Select(Map).ToList(), Then = l.Then }).ToList(),
        Else = choice.Else
    };

    private SortItem Map(SortItem sort) => new()
    {
        Output = sort.Output == null ? null : _outputs[sort.Output],
        Column = MapOrNull(sort.Column),
        Raw = sort.Raw,
        Descending = sort.Descending
    };
}
