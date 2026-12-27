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

    /// <summary>The same as <see cref="Columns"/>, for <see cref="QueryBlock.ResultColumns()"/>.</summary>
    internal IReadOnlyList<BuilderColumn> ColumnsIn(Dictionary<QueryBlock, IReadOnlyList<BuilderColumn>> known) =>
        Block?.ResultColumns(known) ?? _columns.List;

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
    public BuilderColumn? FindColumn(string name) => Columns.FirstOrDefault(c => c.Name.IsSameName(name));

    /// <summary>
    /// True if this is a call, and it certainly does not have the column. This occurs after the user edited the call.
    /// </summary>
    public bool Lacks(string column) => Call != null && _columns.Complete && Column(column) == null;

    public bool Is(string database, string schema, string name) =>
        Kind == SourceKind.Table && Database.IsSameName(database) && Schema.IsSameName(schema) && Name.IsSameName(name);
}

/// <summary>"alias.Column": a column of one specified source on the canvas.</summary>
public sealed record ColumnRef(BuilderTable Table, string Column)
{
    public override string ToString() => $"{Table.Alias}.{Column}";
}
