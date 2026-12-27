namespace LeanSQL.Builder;

public enum BlockRole { Cte, Part, Subquery }

/// <summary>
/// One SELECT: its sources, joins, output columns, WHERE, GROUP BY, HAVING, DISTINCT and TOP.
/// This is only data. The canvas draws it, and <see cref="SqlGenerator"/> writes it.
/// </summary>
public sealed class QueryBlock
{
    private readonly Query _query;
    private string? _topValue;

    internal QueryBlock(Query query, BlockRole role, string? name, QueryBlock? parent)
    {
        _query = query;
        Role = role;
        Name = name;
        Parent = parent;
    }

    public BlockRole Role { get; }

    /// <summary>The name of the CTE or subquery. Null for a part of the result.</summary>
    public string? Name { get; internal set; }

    /// <summary>The block that contains this subquery. Null for CTEs and parts.</summary>
    public QueryBlock? Parent { get; }

    public List<BuilderTable> Tables { get; } = new();
    public List<Join> Joins { get; } = new();
    public List<OutputColumn> Outputs { get; } = new();
    public List<Condition> Filters { get; } = new();
    public List<Condition> GroupFilters { get; } = new();

    /// <summary>
    /// The full SELECT, kept as the import found it, because the builder cannot show it (a CTE
    /// with UNION, GROUP BY ROLLUP, …). If this is set, the user edits the block as SQL, and the lists above are empty.
    /// </summary>
    public string? RawSql { get; set; }

    /// <summary>The reason why the app kept <see cref="RawSql"/>. The app shows it above the SQL.</summary>
    public string? RawReason { get; set; }

    /// <summary>The column names of the kept SELECT, if the import could read them. Blocks that use this block need them.</summary>
    public IReadOnlyList<BuilderColumn>? RawColumns { get; set; }

    /// <summary>The column names after the name of a CTE: src (Id, Id2) AS (…). Null if there are no names.</summary>
    public IReadOnlyList<string>? ColumnList { get; set; }

    public bool IsRaw => RawSql != null;

    /// <summary>
    /// True if <see cref="ResultColumns"/> is the full list. SELECT * has all the columns only if each of its sources has them.
    /// </summary>
    public bool HasAllColumns =>
        ColumnList != null || (IsRaw ? RawColumns != null : Outputs.Count > 0 || Tables.All(t => t.HasAllColumns));

    public bool Distinct { get; set; }
    public bool UseTop { get; set; }

    /// <summary>The value of TOP. Until the block has its own value, this is <see cref="Query.DefaultTop"/>.</summary>
    public string TopValue
    {
        get => _topValue ?? _query.DefaultTop;
        set => _topValue = value;
    }

    public bool TopPercent { get; set; }
    public bool TopWithTies { get; set; }

    /// <summary>
    /// Takes DISTINCT, TOP, the kept SELECT and the column names of a different block, but not its name or its items. A TOP in use keeps
    /// its number, because the other query can have a different default value.
    /// </summary>
    internal void CopyOptions(QueryBlock from)
    {
        (RawSql, RawReason, RawColumns, ColumnList) = (from.RawSql, from.RawReason, from.RawColumns, from.ColumnList);
        (Distinct, UseTop, TopPercent, TopWithTies) = (from.Distinct, from.UseTop, from.TopPercent, from.TopWithTies);
        _topValue = from.UseTop ? from.TopValue : from._topValue;
    }

    /// <summary>
    /// If there is an aggregate or a HAVING filter, this is a grouped query. The query groups on
    /// all columns that do not have an aggregate.
    /// </summary>
    public bool IsGrouped => GroupFilters.Count > 0 || Outputs.Any(o => o.Agg != Aggregate.None);

    /// <summary>Removes all that the canvas shows: the sources and all items that use them. The name and a kept SELECT stay.</summary>
    internal void Clear()
    {
        Tables.Clear();
        Joins.Clear();
        Outputs.Clear();
        Filters.Clear();
        GroupFilters.Clear();
        Distinct = UseTop = TopPercent = TopWithTies = false;
    }

    /// <summary>SELECT * becomes a list of columns. Use this only if <see cref="HasAllColumns"/> is true.</summary>
    internal void TickAllColumns() => Outputs.AddRange(AllColumns().Select(c => new OutputColumn { Ref = c }));

    /// <summary>True for <paramref name="container"/> itself, and for all subselects in it.</summary>
    internal bool IsIn(QueryBlock container) => this == container || Parent?.IsIn(container) == true;

    /// <summary>Something changed. The canvas and the SQL panel update.</summary>
    public event EventHandler? Changed;

    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public IEnumerable<ColumnRef> AllColumns() =>
        Tables.SelectMany(t => t.Columns.Select(c => new ColumnRef(t, c.Name)));

    /// <summary>The subqueries that this block uses: inline sources and WHERE subqueries.</summary>
    public IEnumerable<QueryBlock> Subqueries() =>
        Tables.Where(t => t.Kind == SourceKind.Subquery).Select(t => t.Block!)
            .Concat(Filters.OfType<SubqueryCondition>().Select(f => f.Subquery));

    public BuilderTable AddTable(string database, string schema, string name, IReadOnlyList<BuilderColumn> columns, double x, double y) =>
        AddTable(database, schema, name, SourceColumns.All(columns), x, y);

    public BuilderTable AddTable(string database, string schema, string name, SourceColumns columns, double x, double y) =>
        Add(new BuilderTable { Database = database, Schema = schema, Name = name, Alias = UniqueAlias(name), OwnColumns = columns, X = x, Y = y });

    /// <summary>Adds a CTE or a subquery as a source.</summary>
    public BuilderTable AddSource(QueryBlock block, double x, double y) =>
        Add(new BuilderTable { Block = block, Alias = UniqueAlias(block.Name ?? "q"), X = x, Y = y });

    /// <summary>Adds a CTE or a subquery as a source, to the right of the other boxes.</summary>
    internal BuilderTable AddSource(QueryBlock block)
    {
        var (x, y) = CanvasLayout.RightOf(Tables);
        return AddSource(block, x, y);
    }

    /// <summary>Adds a function call with APPLY.</summary>
    public BuilderTable AddApply(ApplyKind kind, SourceCall call, SourceColumns columns, double x, double y)
    {
        var table = new BuilderTable { Alias = UniqueAlias(call.Name.Split('.')[^1]), Apply = kind, X = x, Y = y };
        table.SetCall(call, columns);
        return Add(table);
    }

    /// <summary>
    /// Uses a subselect as a joined source (None) or with an APPLY. When it becomes an APPLY, its joins go, because an APPLY has
    /// no ON clause. It also goes to the end of the sources. Thus, it can read all the other ones.
    /// </summary>
    public void SetApply(BuilderTable subselect, ApplyKind kind)
    {
        if (subselect.Apply == ApplyKind.None && kind != ApplyKind.None)
        {
            Joins.RemoveAll(j => j.Touches(subselect));
            Tables.Remove(subselect);
            Tables.Add(subselect);
        }
        subselect.Apply = kind;
        NotifyChanged();
    }

    private BuilderTable Add(BuilderTable table)
    {
        Tables.Add(table);
        NotifyChanged();
        return table;
    }

    /// <summary>
    /// Removes a source and all items that refer to it. The calls that read from it also go. Returns those calls.
    /// </summary>
    public IReadOnlyList<BuilderTable> RemoveTable(BuilderTable table)
    {
        var calls = Tables.Where(t => t.ReadsFrom(table)).ToList();
        var gone = calls.Prepend(table).ToHashSet();
        Tables.RemoveAll(gone.Contains);
        Joins.RemoveAll(j => gone.Contains(j.First) || gone.Contains(j.Second));
        RemoveUses(c => gone.Contains(c.Table));
        NotifyChanged();
        return calls;
    }

    /// <summary>
    /// Removes all items of the block that use a column that is gone: outputs, WHEN conditions, filters and join conditions. A join
    /// without conditions also goes. Returns the number of removed items.
    /// </summary>
    internal int RemoveUses(Func<ColumnRef, bool> isGone)
    {
        bool Uses(Condition c) => c.UsedColumns.Any(isGone);

        var removed = Outputs.RemoveAll(o => o.Ref is { } column && isGone(column)) + Filters.RemoveAll(Uses) + GroupFilters.RemoveAll(Uses);
        foreach (var leg in Outputs.Where(o => o.Case != null).SelectMany(o => o.Case!.Legs)) removed += leg.When.RemoveAll(Uses);
        foreach (var join in Joins.Where(j => j.Conditions.Any(Uses)).ToList())
        {
            removed += join.Conditions.RemoveAll(Uses);
            if (join.Conditions.Count == 0) Joins.Remove(join);
        }
        return removed;
    }

    public OutputColumn? OutputFor(BuilderTable table, string column) =>
        Outputs.FirstOrDefault(o => o.Ref?.Table == table && o.Ref.Column == column);

    public bool IsSelected(BuilderTable table, string column) => OutputFor(table, column) != null;

    public void SetSelected(BuilderTable table, string column, bool selected)
    {
        var existing = OutputFor(table, column);
        if (selected && existing == null) Outputs.Add(new OutputColumn { Ref = new ColumnRef(table, column) });
        else if (!selected && existing != null) Outputs.Remove(existing);
        else return;
        NotifyChanged();
    }

    public Join? JoinBetween(BuilderTable a, BuilderTable b) => Joins.FirstOrDefault(j => j.Connects(a, b));

    /// <summary>
    /// False if a join between the two sources has no ON clause to go to: between two APPLYs, or between an APPLY and a source
    /// that it reads (or, for a subselect, that it can read).
    /// </summary>
    public bool CanJoin(BuilderTable a, BuilderTable b)
    {
        if (a.Apply == ApplyKind.None && b.Apply == ApplyKind.None) return true;
        if (a.Apply != ApplyKind.None && b.Apply != ApplyKind.None) return false;
        var (apply, other) = a.Apply != ApplyKind.None ? (a, b) : (b, a);
        return apply.Call != null ? !apply.ReadsFrom(other) : Tables.IndexOf(other) > Tables.IndexOf(apply);
    }

    /// <summary>Adds a join. If a join between the same two sources exists, this join replaces it.</summary>
    public void SetJoin(Join join)
    {
        Joins.RemoveAll(j => j.Connects(join.First, join.Second));
        Joins.Add(join);
        NotifyChanged();
    }

    public void RemoveJoin(Join join)
    {
        Joins.RemoveAll(j => j.Connects(join.First, join.Second));
        NotifyChanged();
    }

    /// <summary>Changes the alias of a source. Returns false if a different source uses that alias.</summary>
    public bool RenameAlias(BuilderTable table, string alias)
    {
        alias = alias.Trim();
        if (alias.Length == 0 || Tables.Any(t => t != table && t.Alias.IsSameName(alias))) return false;
        table.Alias = alias;
        NotifyChanged();
        return true;
    }

    /// <summary>
    /// The names of the output columns in the SQL. CTEs, subqueries and UNION parts
    /// must have a unique name for each column. Thus, aggregates and expressions without a name get a name,
    /// and names that occur more than one time get the source alias (or a number).
    /// </summary>
    public IReadOnlyList<string> OutputNames()
    {
        var raw = Outputs.Select((o, i) =>
            !string.IsNullOrWhiteSpace(o.Alias) ? o.Alias.Trim()
            : o.Ref == null ? (o.Agg == Aggregate.None ? $"Expr{i + 1}" : $"{o.Agg}_Expr{i + 1}")
            : o.Agg == Aggregate.None ? o.Ref.Column
            : $"{o.Agg}_{o.Ref.Column}").ToList();

        var counts = raw.GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            var name = raw[i];
            if (counts[name] > 1 && string.IsNullOrWhiteSpace(Outputs[i].Alias) && Outputs[i].Ref is { } r)
                name = $"{name}_{r.Table.Alias}";
            var unique = name;
            for (var n = 2; !used.Add(unique); n++) unique = $"{name}_{n}";
            names.Add(unique);
        }
        return names;
    }

    /// <summary>The columns that this block returns, as a block that uses it as a source sees them.</summary>
    public IReadOnlyList<BuilderColumn> ResultColumns() => ResultColumns(new Dictionary<QueryBlock, IReadOnlyList<BuilderColumn>>());

    /// <param name="known">The columns that this call already found. Without them, a CTE that reads a CTE that reads a CTE takes
    /// many times longer with each step.</param>
    internal IReadOnlyList<BuilderColumn> ResultColumns(Dictionary<QueryBlock, IReadOnlyList<BuilderColumn>> known)
    {
        if (known.TryGetValue(this, out var found)) return found;
        var columns = SelectedColumns(known);
        return known[this] = ColumnList == null ? columns
            : ColumnList.Select((name, i) => new BuilderColumn { Name = name, Type = i < columns.Count ? columns[i].Type : "" }).ToList();
    }

    /// <summary>The columns of the SELECT, before the names of <see cref="ColumnList"/>.</summary>
    private IReadOnlyList<BuilderColumn> SelectedColumns(Dictionary<QueryBlock, IReadOnlyList<BuilderColumn>> known)
    {
        if (IsRaw) return RawColumns ?? Array.Empty<BuilderColumn>();
        if (Outputs.Count == 0)
            return Tables.SelectMany(t => t.ColumnsIn(known)).Select(c => new BuilderColumn { Name = c.Name, Type = c.Type }).ToList();

        string TypeOf(ColumnRef r) => r.Table.ColumnsIn(known).FirstOrDefault(c => c.Name == r.Column)?.Type ?? "";
        var names = OutputNames();
        return Outputs.Select((o, i) => new BuilderColumn
        {
            Name = names[i],
            Type = o.Agg is Aggregate.Count or Aggregate.CountDistinct ? "int"
                 : Formatting.ResultType(o.Steps, o.Ref is { } r ? TypeOf(r) : "expression")
        }).ToList();
    }

    public int ColumnCount => ResultColumns().Count;

    /// <summary>The first letters of the words in the name (WEBSHOP_REQUISITION → wr, OrderLines → ol), made unique.</summary>
    private string UniqueAlias(string sourceName)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(sourceName, "[A-Z]?[a-z0-9]+|[A-Z0-9]+(?![a-z])")
            .Select(m => m.Value).Where(w => w.Length > 0).Take(4);
        var alias = string.Concat(words.Select(w => char.ToLowerInvariant(w[0])));
        if (alias.Length == 0 || !char.IsLetter(alias[0])) alias = "t" + alias;
        return NameText.Free(alias, a => Tables.Any(t => t.Alias.IsSameName(a)));
    }
}
