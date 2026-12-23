namespace LeanSQL.Builder;

/// <summary>
/// Copies a query, or one block with the items that it needs. The copy has its own blocks and sources. Thus, a change in one of
/// the two queries never changes the other one. Pure.
/// </summary>
public sealed class QueryCopy
{
    private readonly Query _to;
    private readonly Dictionary<QueryBlock, QueryBlock> _blocks = new();
    private readonly Dictionary<BuilderTable, BuilderTable> _tables = new();
    private readonly Dictionary<OutputColumn, OutputColumn> _outputs = new();

    private QueryCopy(Query to) => _to = to;

    /// <summary>The full query, with the positions of its boxes.</summary>
    public static Query Of(Query from)
    {
        var to = from.EmptyCopy(from.StaysInDatabase);
        var copy = new QueryCopy(to);
        copy.AddCtes(from.Ctes);
        copy.AddBlock(from.Parts[0], to.Parts[0]);
        foreach (var part in from.Parts.Skip(1)) copy.AddBlock(part, to.AddPart());
        copy.Fill();

        for (var i = 0; i < from.SetOps.Count; i++) to.SetOps[i] = from.SetOps[i];
        to.OrderBy.AddRange(from.OrderBy.Select(copy.Map));
        to.Suffix = from.Suffix;
        to.Variables.CopyFrom(from.Variables);
        return to;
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
        if (to.Role != BlockRole.Part) to.Name = from.Name;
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
