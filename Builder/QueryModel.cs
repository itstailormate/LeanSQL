namespace LeanSQL.Builder;

/// <summary>A column of a source on the builder canvas.</summary>
public sealed class BuilderColumn
{
    public required string Name { get; init; }
    public required string Type { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsForeignKey { get; init; }
}

public enum SourceKind { Table, Cte, Subquery }

/// <summary>
/// A source on a block's canvas: a database table or view, a CTE, or an inline subquery
/// (a SELECT in the FROM clause). CTE and subquery columns are that block's output columns.
/// </summary>
public sealed class BuilderTable
{
    private readonly string _name = "";
    private readonly IReadOnlyList<BuilderColumn> _columns = Array.Empty<BuilderColumn>();

    public string Database { get; set; } = "";
    public string Schema { get; init; } = "";
    public string Name { get => Block?.Name ?? _name; init => _name = value; }

    /// <summary>The CTE or subquery this source reads from; null for a database table.</summary>
    public QueryBlock? Block { get; init; }

    public required string Alias { get; set; }

    /// <summary>Table hints kept as written, e.g. "NOLOCK" (written as WITH (NOLOCK)).</summary>
    public string Hints { get; set; } = "";

    public IReadOnlyList<BuilderColumn> Columns { get => Block?.ResultColumns() ?? _columns; init => _columns = value; }

    /// <summary>Position on the canvas.</summary>
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>The box shows only selected, joined and key columns (▸).</summary>
    public bool Compact { get; set; }

    public SourceKind Kind => Block == null ? SourceKind.Table : Block.Role == BlockRole.Cte ? SourceKind.Cte : SourceKind.Subquery;

    public string DisplayName => Kind == SourceKind.Table && Schema.Length > 0 ? $"{Schema}.{Name}" : Name;

    /// <summary>How a source reads in dropdowns: "wr · ods.WEBSHOP_REQUISITION".</summary>
    public override string ToString() => $"{Alias} · {DisplayName}";

    public BuilderColumn? Column(string name) => Columns.FirstOrDefault(c => c.Name == name);

    public bool Is(string database, string schema, string name) =>
        Kind == SourceKind.Table &&
        string.Equals(Database, database, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Schema, schema, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>"alias.Column": a column of a specific source on the canvas.</summary>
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

/// <summary>A comparison used in a join's ON clause, in WHERE or in HAVING.</summary>
public sealed class Condition
{
    /// <summary>AND / OR before this condition; ignored for the first one.</summary>
    public string Connector { get; set; } = "AND";

    public required ColumnRef Left { get; set; }

    /// <summary>HAVING only: compare an aggregate of <see cref="Left"/>, e.g. COUNT(a.Id) &gt; 10.</summary>
    public Aggregate Agg { get; set; }

    public CompareOp Op { get; set; } = CompareOp.Equal;

    /// <summary>Compare with another column; when null, <see cref="Value"/> is used.</summary>
    public ColumnRef? RightColumn { get; set; }

    /// <summary>A literal (quoted automatically from the column type), a comma list for IN, or "=expression" for raw SQL.</summary>
    public string Value { get; set; } = "";

    /// <summary>Upper bound for BETWEEN.</summary>
    public string Value2 { get; set; } = "";

    /// <summary>The SELECT for IN / NOT IN / EXISTS / NOT EXISTS (subquery).</summary>
    public QueryBlock? Subquery { get; set; }

    /// <summary>
    /// SQL kept as written by an import, for a condition the builder can't show (e.g. a function
    /// on the left, or a parenthesised OR group). When set, it is the whole condition; the other
    /// fields are not used.
    /// </summary>
    public string? Raw { get; set; }

    /// <summary>COLLATE for a column-to-column comparison (written after the right column); empty for none.</summary>
    public string Collation { get; set; } = "";

    public bool ComparesColumns => RightColumn != null;

    public bool UsesSubquery => Op is CompareOp.InSubquery or CompareOp.NotInSubquery or CompareOp.Exists or CompareOp.NotExists;

    public bool References(BuilderTable table) => Left.Table == table || RightColumn?.Table == table;

    public Condition Clone() => (Condition)MemberwiseClone();
}

/// <summary>
/// A join between two sources. <see cref="Kind"/> reads as "First KIND JOIN Second":
/// Left keeps every row of <see cref="First"/>.
/// </summary>
public sealed class Join
{
    public required BuilderTable First { get; init; }
    public required BuilderTable Second { get; init; }
    public JoinKind Kind { get; set; } = JoinKind.Inner;
    public List<Condition> Conditions { get; init; } = new();

    public bool Connects(BuilderTable a, BuilderTable b) => (First == a && Second == b) || (First == b && Second == a);
    public bool Touches(BuilderTable t) => First == t || Second == t;

    public Join Clone() => new()
    {
        First = First,
        Second = Second,
        Kind = Kind,
        Conditions = Conditions.Select(c => c.Clone()).ToList()
    };
}

/// <summary>One "WHEN conditions THEN result" leg of a CASE column.</summary>
public sealed class CaseLeg
{
    /// <summary>Joined by each condition's AND / OR (the first one's is ignored).</summary>
    public List<Condition> When { get; init; } = new();

    /// <summary>The result, typed like a filter value: quoted for you, numbers and NULL as typed, "=expr" for SQL.</summary>
    public string Then { get; set; } = "";

    public CaseLeg Clone() => new() { When = When.Select(c => c.Clone()).ToList(), Then = Then };
}

/// <summary>CASE WHEN … THEN … [WHEN …] [ELSE …] END.</summary>
public sealed class CaseExpression
{
    public List<CaseLeg> Legs { get; init; } = new();

    /// <summary>Result when no leg matches; empty means no ELSE (NULL).</summary>
    public string Else { get; set; } = "";

    public CaseExpression Clone() => new() { Legs = Legs.Select(l => l.Clone()).ToList(), Else = Else };
}

/// <summary>
/// A column in the SELECT list, in display order: a source column (<see cref="Ref"/>), a CASE
/// column (<see cref="Case"/>), or a calculated expression (<see cref="Expression"/>).
/// </summary>
public sealed class OutputColumn
{
    /// <summary>The source column; null for CASE and calculated columns.</summary>
    public ColumnRef? Ref { get; init; }

    /// <summary>A CASE column, edited in its own dialog.</summary>
    public CaseExpression? Case { get; set; }

    /// <summary>SQL typed by the user for a calculated column, e.g. ISNULL(r.FNAVN, '').</summary>
    public string Expression { get; set; } = "";

    public Aggregate Agg { get; set; }

    /// <summary>Formatting steps (CONVERT, COALESCE, YEAR, …), applied to the value before any aggregate.</summary>
    public List<FormatStep> Steps { get; init; } = new();

    /// <summary>Optional "AS" name typed by the user.</summary>
    public string? Alias { get; set; }

    public bool IsCalculated => Ref == null && Case == null;
}

/// <summary>One ORDER BY item: an output column of the (first) part, or a source column.</summary>
public sealed class SortItem
{
    public OutputColumn? Output { get; set; }
    public ColumnRef? Column { get; set; }

    /// <summary>A sort expression kept as written by an import; when set, Output and Column are not used.</summary>
    public string? Raw { get; set; }
    public bool Descending { get; set; }
}

public enum BlockRole { Cte, Part, Subquery }

/// <summary>
/// One SELECT: its sources, joins, output columns, WHERE, GROUP BY / HAVING, DISTINCT and TOP.
/// Plain data: the canvas draws it, <see cref="SqlGenerator"/> writes it.
/// </summary>
public sealed class QueryBlock
{
    internal QueryBlock(BlockRole role, string? name, QueryBlock? parent)
    {
        Role = role;
        Name = name;
        Parent = parent;
    }

    public BlockRole Role { get; }

    /// <summary>CTE or subquery name; null for a part of the result.</summary>
    public string? Name { get; internal set; }

    /// <summary>The block a subquery belongs to; null for CTEs and parts.</summary>
    public QueryBlock? Parent { get; }

    public List<BuilderTable> Tables { get; } = new();
    public List<Join> Joins { get; } = new();
    public List<OutputColumn> Outputs { get; } = new();
    public List<Condition> Filters { get; } = new();
    public List<Condition> GroupFilters { get; } = new();

    /// <summary>
    /// The whole SELECT kept as written by an import, because the builder can't show it (APPLY,
    /// a CTE with UNION, …). When set, the block is edited as SQL and the lists above are empty.
    /// </summary>
    public string? RawSql { get; set; }

    /// <summary>Why <see cref="RawSql"/> was kept, shown above the SQL.</summary>
    public string? RawReason { get; set; }

    /// <summary>The kept SELECT's column names, where the import could read them (for blocks that use it).</summary>
    public IReadOnlyList<BuilderColumn>? RawColumns { get; set; }

    public bool IsRaw => RawSql != null;

    public bool Distinct { get; set; }
    public bool UseTop { get; set; }
    public string TopValue { get; set; } = "100";
    public bool TopPercent { get; set; }
    public bool TopWithTies { get; set; }

    /// <summary>
    /// Any aggregate or HAVING filter makes this a grouped query: every column that isn't
    /// aggregated is grouped on.
    /// </summary>
    public bool IsGrouped => GroupFilters.Count > 0 || Outputs.Any(o => o.Agg != Aggregate.None);

    /// <summary>Anything changed; the canvas and SQL panel refresh.</summary>
    public event EventHandler? Changed;

    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public IEnumerable<ColumnRef> AllColumns() =>
        Tables.SelectMany(t => t.Columns.Select(c => new ColumnRef(t, c.Name)));

    /// <summary>Subqueries used by this block: inline sources and WHERE subqueries.</summary>
    public IEnumerable<QueryBlock> Subqueries() =>
        Tables.Where(t => t.Kind == SourceKind.Subquery).Select(t => t.Block!)
            .Concat(Filters.Where(f => f.UsesSubquery && f.Subquery != null).Select(f => f.Subquery!));

    public BuilderTable AddTable(string database, string schema, string name, IReadOnlyList<BuilderColumn> columns, double x, double y) =>
        Add(new BuilderTable { Database = database, Schema = schema, Name = name, Alias = UniqueAlias(name), Columns = columns, X = x, Y = y });

    /// <summary>Adds a CTE or a subquery as a source.</summary>
    public BuilderTable AddSource(QueryBlock block, double x, double y) =>
        Add(new BuilderTable { Block = block, Alias = UniqueAlias(block.Name ?? "q"), X = x, Y = y });

    private BuilderTable Add(BuilderTable table)
    {
        Tables.Add(table);
        NotifyChanged();
        return table;
    }

    /// <summary>Removes a source and everything that refers to it.</summary>
    public void RemoveTable(BuilderTable table)
    {
        Tables.Remove(table);
        Joins.RemoveAll(j => j.Touches(table));
        Outputs.RemoveAll(o => o.Ref?.Table == table);
        foreach (var output in Outputs.Where(o => o.Case != null))
            foreach (var leg in output.Case!.Legs) leg.When.RemoveAll(c => c.References(table));
        Filters.RemoveAll(f => f.References(table));
        GroupFilters.RemoveAll(f => f.References(table));
        NotifyChanged();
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

    /// <summary>Adds a join, or replaces the existing join between the same two sources.</summary>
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

    /// <summary>Changes a source's alias; returns false if another source already uses it.</summary>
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
    /// The names of the output columns as the SQL writes them. CTEs, subqueries and UNION parts
    /// need every column named and unique, so unnamed aggregates and expressions get a name,
    /// and repeated names get the source alias (or a number).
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

    /// <summary>The columns this block returns, as seen by a block that uses it as a source.</summary>
    public IReadOnlyList<BuilderColumn> ResultColumns()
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

    /// <summary>Initials of the name's words (WEBSHOP_REQUISITION → wr, OrderLines → ol), made unique.</summary>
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
/// The whole statement: CTEs (WITH), one or more parts combined with UNION / EXCEPT / INTERSECT,
/// and the ORDER BY of the result. Subqueries hang off the blocks that use them.
/// </summary>
public sealed class Query
{
    private int _subqueryCounter;

    public Query() => Parts.Add(Create(BlockRole.Part, null, null));

    public List<QueryBlock> Ctes { get; } = new();
    public List<QueryBlock> Parts { get; } = new();

    /// <summary>SetOps[i] combines Parts[i] and Parts[i + 1].</summary>
    public List<SetOperator> SetOps { get; } = new();

    public List<SortItem> OrderBy { get; } = new();

    /// <summary>Kept as written after ORDER BY: OFFSET … FETCH, FOR XML / JSON, OPTION (…).</summary>
    public string Suffix { get; set; } = "";

    /// <summary>Anything in any block changed.</summary>
    public event EventHandler? Changed;

    public void NotifyChanged()
    {
        Prune();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private QueryBlock Create(BlockRole role, string? name, QueryBlock? parent)
    {
        var block = new QueryBlock(role, name, parent);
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

    /// <summary>A new subquery of <paramref name="parent"/>; the caller adds it as a source or to a filter.</summary>
    public QueryBlock NewSubquery(QueryBlock parent) => Create(BlockRole.Subquery, $"Subselect{++_subqueryCounter}", parent);

    /// <summary>Removes a subselect together with the source box or WHERE filter that uses it.</summary>
    public void RemoveSubquery(QueryBlock sub)
    {
        if (sub.Parent is not { } parent) return;
        if (parent.Tables.FirstOrDefault(t => t.Block == sub) is { } source)
        {
            parent.RemoveTable(source); // notifies
            return;
        }
        parent.Filters.RemoveAll(f => f.Subquery == sub);
        NotifyChanged();
    }

    /// <summary>Removes a CTE and every source that reads from it.</summary>
    public void RemoveCte(QueryBlock cte)
    {
        foreach (var block in AllBlocks().ToList())
            foreach (var source in block.Tables.Where(t => t.Block == cte).ToList())
                block.RemoveTable(source);
        Ctes.Remove(cte);
        NotifyChanged();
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

    /// <summary>Renames a CTE or subquery; CTE names must be unique.</summary>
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

    /// <summary>Every block: CTEs, parts, and the subqueries inside them.</summary>
    public IEnumerable<QueryBlock> AllBlocks() => Ctes.Concat(Parts).SelectMany(WithSubqueries);

    private static IEnumerable<QueryBlock> WithSubqueries(QueryBlock block) =>
        new[] { block }.Concat(block.Subqueries().SelectMany(WithSubqueries));

    public static QueryBlock TopLevel(QueryBlock block)
    {
        while (block.Parent != null) block = block.Parent;
        return block;
    }

    /// <summary>CTEs a block may read from: all of them for the result, only earlier ones inside a CTE.</summary>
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

    /// <summary>The database the query runs in: the first table's (others get three-part names), else <see cref="DefaultDatabase"/>.</summary>
    public string? Database =>
        AllBlocks().SelectMany(b => b.Tables).FirstOrDefault(t => t.Kind == SourceKind.Table)?.Database ?? DefaultDatabase;

    /// <summary>The query tab's database when the query was imported.</summary>
    public string? DefaultDatabase { get; set; }

    /// <summary>
    /// Points the query at another database (the toolbar's Database dropdown): every table of the database it
    /// ran in moves along; tables of a third database keep their three-part names.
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

    /// <summary>Sorting by a source column (not an output) only works for a single, ungrouped, non-DISTINCT part.</summary>
    public bool AllowsColumnSort => Parts.Count == 1 && !Parts[0].IsGrouped && !Parts[0].Distinct;

    /// <summary>Drops sort items whose column is gone or no longer allowed.</summary>
    private void Prune()
    {
        var first = Parts[0];
        OrderBy.RemoveAll(s => s.Raw == null && (s.Output != null
            ? !first.Outputs.Contains(s.Output)
            : s.Column == null || !AllowsColumnSort || !first.Tables.Contains(s.Column.Table)));
    }
}
