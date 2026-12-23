namespace LeanSQL.Builder;

/// <summary>A column of a source on the builder canvas.</summary>
public sealed class BuilderColumn
{
    public required string Name { get; init; }
    public required string Type { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsForeignKey { get; init; }
}

public enum SourceKind { Table, Cte, Subquery, Function }

/// <summary>
/// A source on the canvas of a block. The source is a database table or view, a CTE, or an inline subquery
/// (a SELECT in the FROM clause). The columns of a CTE or a subquery are the output columns of that block.
/// With APPLY, the source can also be a function call (<see cref="Call"/>).
/// </summary>
public sealed class BuilderTable
{
    private readonly string _name = "";
    private SourceColumns _columns = SourceColumns.None;

    public string Database { get; set; } = "";
    public string Schema { get; init; } = "";
    public string Name { get => Call?.Name ?? Block?.Name ?? _name; init => _name = value; }

    /// <summary>The CTE or subquery that this source reads from. Null for a database table.</summary>
    public QueryBlock? Block { get; init; }

    /// <summary>CROSS APPLY or OUTER APPLY, for a call or a subselect. None for a source that is joined.</summary>
    public ApplyKind Apply { get; set; }

    /// <summary>The function call that this source reads from. Null for all other sources.</summary>
    public SourceCall? Call { get; private set; }

    public void SetCall(SourceCall call, SourceColumns columns)
    {
        Call = call;
        _columns = columns;
    }

    /// <summary>Changes one SQL part of the call. The columns stay the same (a variable got a new name).</summary>
    internal void RewriteCall(int part, string sql) =>
        Call = Call! with { Parts = Call.Parts.Select((p, i) => i == part ? p with { Sql = sql } : p).ToList() };

    /// <summary>A copy that reads from <paramref name="block"/>, the copy of <see cref="Block"/>. Then <see cref="MapCall"/> follows.</summary>
    internal BuilderTable CopyReading(QueryBlock? block) => new()
    {
        Database = Database, Schema = Schema, Name = _name, Block = block, Apply = Apply, Call = Call, Alias = Alias, Hints = Hints,
        OwnColumns = _columns, X = X, Y = Y, Compact = Compact
    };

    /// <summary>The call then reads the columns that <paramref name="map"/> gives.</summary>
    internal void MapCall(Func<ColumnRef, ColumnRef> map)
    {
        if (Call == null) return;
        Call = Call with { Parts = Call.Parts.Select(p => p.Column is { } column ? p with { Column = map(column) } : p).ToList() };
    }

    /// <summary>True if <see cref="Columns"/> is the full list. Only then can the app write the columns in place of "*".</summary>
    public bool HasAllColumns => Block?.HasAllColumns ?? _columns.Complete;

    /// <summary>True if this is a call that reads <paramref name="source"/>, directly or through a different call.</summary>
    public bool ReadsFrom(BuilderTable source) => Call is { } call && call.Reads.Any(r => r == source || r.ReadsFrom(source));

    public required string Alias { get; set; }

    /// <summary>Table hints, kept as the user wrote them, for example "NOLOCK" (the SQL is WITH (NOLOCK)).</summary>
    public string Hints { get; set; } = "";

    public IReadOnlyList<BuilderColumn> Columns { get => Block?.ResultColumns() ?? _columns.List; init => _columns = SourceColumns.All(value); }

    /// <summary>The columns of a table or a function, and if the list is complete.</summary>
    public SourceColumns OwnColumns { init => _columns = value; }

    /// <summary>The position on the canvas.</summary>
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>If true, the box shows only the selected, joined and key columns (▸).</summary>
    public bool Compact { get; set; }

    public SourceKind Kind =>
        Call != null ? SourceKind.Function
        : Block == null ? SourceKind.Table
        : Block.Role == BlockRole.Cte ? SourceKind.Cte : SourceKind.Subquery;

    public string DisplayName => Kind == SourceKind.Table && Schema.Length > 0 ? $"{Schema}.{Name}" : Name;

    /// <summary>The text of a source in the dropdowns, for example "wr · ods.WEBSHOP_REQUISITION".</summary>
    public override string ToString() => $"{Alias} · {DisplayName}";

    public BuilderColumn? Column(string name) => Columns.FirstOrDefault(c => c.Name == name);

    /// <summary>The column with this name in SQL, where upper case and lower case are the same.</summary>
    public BuilderColumn? FindColumn(string name) =>
        Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True if this is a call, and it certainly does not have the column. This occurs after the user edited the call.
    /// </summary>
    public bool Lacks(string column) => Call != null && _columns.Complete && Column(column) == null;

    public bool Is(string database, string schema, string name) =>
        Kind == SourceKind.Table &&
        string.Equals(Database, database, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Schema, schema, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>"alias.Column": a column of one specified source on the canvas.</summary>
public sealed record ColumnRef(BuilderTable Table, string Column)
{
    public override string ToString() => $"{Table.Alias}.{Column}";
}

public enum JoinKind { Inner, Left, Right, Full }

public enum CompareOp
{
    Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual, Like, NotLike, In, NotIn, Between, IsNull, IsNotNull,
    InSubquery, NotInSubquery, Exists, NotExists
}

public enum Aggregate { None, Count, CountDistinct, Sum, Avg, Min, Max }

public enum SetOperator { UnionAll, Union, Except, Intersect }

/// <summary>
/// A condition in the ON clause of a join, in WHERE, in HAVING, or in a WHEN part of a CASE column. There are three types:
/// a column comparison, a subquery (IN / EXISTS), and SQL as written.
/// </summary>
public abstract class Condition
{
    /// <summary>AND or OR before this condition. The first condition ignores this value.</summary>
    public string Connector { get; set; } = "AND";

    /// <summary>
    /// The columns that the condition uses. If one of them goes (for example, because the user removes its table), the condition
    /// also goes.
    /// </summary>
    public abstract IEnumerable<ColumnRef> UsedColumns { get; }

    public abstract Condition Clone();
}

/// <summary>A column (or its aggregate) compared with a value or with a different column.</summary>
public sealed class ColumnCondition : Condition
{
    public required ColumnRef Left { get; set; }

    /// <summary>Only for HAVING: compare an aggregate of <see cref="Left"/>, for example COUNT(a.Id) &gt; 10.</summary>
    public Aggregate Agg { get; set; }

    /// <summary>The operator. The operators with a subselect are not permitted here: refer to <see cref="SubqueryCondition"/>.</summary>
    public CompareOp Op { get; set; } = CompareOp.Equal;

    /// <summary>Compare with a different column. If this is null, the comparison uses <see cref="Value"/>.</summary>
    public ColumnRef? RightColumn { get; set; }

    /// <summary>A literal (the column type sets the quotes), a comma list for IN, or "=expression" for raw SQL.</summary>
    public string Value { get; set; } = "";

    /// <summary>The upper limit for BETWEEN.</summary>
    public string Value2 { get; set; } = "";

    /// <summary>COLLATE for a comparison of two columns. The SQL puts it after the right column. Empty if there is no collation.</summary>
    public string Collation { get; set; } = "";

    public bool ComparesColumns => RightColumn != null;

    public override IEnumerable<ColumnRef> UsedColumns => RightColumn is { } right ? new[] { Left, right } : new[] { Left };

    public override ColumnCondition Clone() => (ColumnCondition)MemberwiseClone();
}

/// <summary>"column IN (SELECT …)" or "EXISTS (SELECT …)", with or without NOT. Only for WHERE.</summary>
public sealed class SubqueryCondition : Condition
{
    /// <summary>The column that IN compares. Null for EXISTS, which does not compare a column.</summary>
    public ColumnRef? Column { get; set; }

    public bool Not { get; init; }

    public required QueryBlock Subquery { get; init; }

    public CompareOp Op => Column == null
        ? Not ? CompareOp.NotExists : CompareOp.Exists
        : Not ? CompareOp.NotInSubquery : CompareOp.InSubquery;

    public override IEnumerable<ColumnRef> UsedColumns => Column is { } column ? new[] { column } : Array.Empty<ColumnRef>();

    public override SubqueryCondition Clone() => (SubqueryCondition)MemberwiseClone();
}

/// <summary>
/// A condition as SQL, used without a change. The user typed it, or the import kept it because the builder cannot show
/// it (for example, a function on the left side, or an OR group in parentheses).
/// </summary>
public sealed class SqlCondition : Condition
{
    public required string Sql { get; set; }

    /// <summary>
    /// Always empty: the builder does not read the SQL. Thus, the condition stays when the user removes a table, and the
    /// user decides what to do with it.
    /// </summary>
    public override IEnumerable<ColumnRef> UsedColumns => Array.Empty<ColumnRef>();

    public override SqlCondition Clone() => (SqlCondition)MemberwiseClone();
}

/// <summary>
/// A join between two sources. Read <see cref="Kind"/> as "First KIND JOIN Second".
/// For example, Left keeps all rows of <see cref="First"/>.
/// </summary>
public sealed class Join
{
    public required BuilderTable First { get; init; }
    public required BuilderTable Second { get; init; }
    public JoinKind Kind { get; set; } = JoinKind.Inner;
    public List<Condition> Conditions { get; init; } = new();

    public bool Connects(BuilderTable a, BuilderTable b) => (First == a && Second == b) || (First == b && Second == a);
    public bool Touches(BuilderTable t) => First == t || Second == t;

    /// <summary>The source on the other side of <paramref name="t"/>.</summary>
    public BuilderTable Other(BuilderTable t) => First == t ? Second : First;

    public Join Clone() => new()
    {
        First = First,
        Second = Second,
        Kind = Kind,
        Conditions = Conditions.Select(c => c.Clone()).ToList()
    };
}

/// <summary>One "WHEN conditions THEN result" part of a CASE column.</summary>
public sealed class CaseLeg
{
    /// <summary>The AND or OR of each condition joins the conditions. The app ignores the AND or OR of the first condition.</summary>
    public List<ColumnCondition> When { get; init; } = new();

    /// <summary>
    /// The result. Type it the same as a filter value: the app puts text in quotes, numbers and NULL stay as typed, and
    /// "=expr" is SQL.
    /// </summary>
    public string Then { get; set; } = "";

    public CaseLeg Clone() => new() { When = When.Select(c => c.Clone()).ToList(), Then = Then };
}

/// <summary>CASE WHEN … THEN … [WHEN …] [ELSE …] END.</summary>
public sealed class CaseExpression
{
    public List<CaseLeg> Legs { get; init; } = new();

    /// <summary>The result if no part matches. If this is empty, there is no ELSE (the result is NULL).</summary>
    public string Else { get; set; } = "";

    public CaseExpression Clone() => new() { Legs = Legs.Select(l => l.Clone()).ToList(), Else = Else };
}

/// <summary>
/// A column in the SELECT list, in the order of the display. It is a source column (<see cref="Ref"/>), a CASE
/// column (<see cref="Case"/>), or a calculated expression (<see cref="Expression"/>).
/// </summary>
public sealed class OutputColumn
{
    /// <summary>The source column. Null for CASE columns and calculated columns.</summary>
    public ColumnRef? Ref { get; init; }

    /// <summary>A CASE column. The user edits it in a separate dialog.</summary>
    public CaseExpression? Case { get; set; }

    /// <summary>The SQL that the user typed for a calculated column, for example ISNULL(r.FNAVN, '').</summary>
    public string Expression { get; set; } = "";

    public Aggregate Agg { get; set; }

    /// <summary>The formatting steps (CONVERT, COALESCE, YEAR, …). The app applies them to the value before an aggregate.</summary>
    public List<FormatStep> Steps { get; init; } = new();

    /// <summary>The optional "AS" name that the user typed.</summary>
    public string? Alias { get; set; }

    public bool IsCalculated => Ref == null && Case == null;
}

/// <summary>One ORDER BY item: an output column of the first part, or a source column.</summary>
public sealed class SortItem
{
    public OutputColumn? Output { get; set; }
    public ColumnRef? Column { get; set; }

    /// <summary>A sort expression, kept as the import found it. If this is set, Output and Column have no function.</summary>
    public string? Raw { get; set; }
    public bool Descending { get; set; }
}

public enum BlockRole { Cte, Part, Subquery }

/// <summary>
/// The result of an edit of a call. <paramref name="Removed"/> is the number of items that used columns that the call does not
/// have now. <paramref name="Broken"/> has the calls that still read such a column.
/// </summary>
public sealed record CallChange(int Removed, IReadOnlyList<BuilderTable> Broken);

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
        if (alias.Length == 0 || Tables.Any(t => t != table && string.Equals(t.Alias, alias, StringComparison.OrdinalIgnoreCase)))
            return false;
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
    public IReadOnlyList<BuilderColumn> ResultColumns()
    {
        var columns = SelectedColumns();
        if (ColumnList == null) return columns;
        return ColumnList.Select((name, i) => new BuilderColumn { Name = name, Type = i < columns.Count ? columns[i].Type : "" }).ToList();
    }

    /// <summary>The columns of the SELECT, before the names of <see cref="ColumnList"/>.</summary>
    private IReadOnlyList<BuilderColumn> SelectedColumns()
    {
        if (IsRaw) return RawColumns ?? Array.Empty<BuilderColumn>();
        if (Outputs.Count == 0)
            return Tables.SelectMany(t => t.Columns).Select(c => new BuilderColumn { Name = c.Name, Type = c.Type }).ToList();

        var names = OutputNames();
        return Outputs.Select((o, i) => new BuilderColumn
        {
            Name = names[i],
            Type = o.Agg is Aggregate.Count or Aggregate.CountDistinct ? "int"
                 : Formatting.ResultType(o.Steps, o.Ref is { } r ? r.Table.Column(r.Column)?.Type ?? "" : "expression")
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

        var candidate = alias;
        for (var n = 2; Tables.Any(t => string.Equals(t.Alias, candidate, StringComparison.OrdinalIgnoreCase)); n++)
            candidate = alias + n;
        return candidate;
    }
}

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

    public void NotifyChanged()
    {
        PruneSorts();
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
        for (var n = 2; Ctes.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)); n++) name = $"Cte{n}";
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

        var removed = block.RemoveUses(IsGone) + PruneSorts();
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
        if (block.Role == BlockRole.Cte &&
            Ctes.Any(c => c != block && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))) return false;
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
            if (from == null || string.Equals(table.Database, from, StringComparison.OrdinalIgnoreCase))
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

    /// <summary>Removes the sort items whose column is not there or is not permitted. Returns their number.</summary>
    private int PruneSorts()
    {
        var first = Parts[0];
        return OrderBy.RemoveAll(s => s.Raw == null && (s.Output != null
            ? !first.Outputs.Contains(s.Output)
            : s.Column is not { } column || !AllowsColumnSort || !first.Tables.Contains(column.Table) || column.Table.Lacks(column.Column)));
    }
}
