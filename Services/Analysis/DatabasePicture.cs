namespace LeanSQL.Services.Analysis;

/// <summary>One column of a table, as the catalog read gives it.</summary>
public sealed record AnalysedColumn(int Ordinal, string Name, string DataType, short MaxLength, bool Nullable, bool InKey)
{
    /// <summary>varchar(max), nvarchar(max), varbinary(max), xml and similar types: max_length is -1.</summary>
    public bool IsMax => MaxLength == -1;
}

/// <summary>A user table with its columns, row count and size (KB).</summary>
public sealed record AnalysedTable(int ObjectId, string Schema, string Name, string Prefix, long Rows, long ReservedKb,
    long UsedKb, IReadOnlyList<AnalysedColumn> Columns)
{
    /// <summary>True if a primary key or a non-filtered unique index exists (a column is in one).</summary>
    public bool HasKey => Columns.Any(c => c.InKey);

    /// <summary>schema.name for the display (without quotes).</summary>
    public string FullName => $"{Schema}.{Name}";

    /// <summary>The declared row size in bytes: the sum of max_length of the columns that are not (max).</summary>
    public int DeclaredWidth => Columns.Where(c => !c.IsMax).Sum(c => c.MaxLength);

    public int MaxColumns => Columns.Count(c => c.IsMax);

    public AnalysedColumn? Column(int columnId) => Columns.FirstOrDefault(c => c.Ordinal == columnId);
}

/// <summary>An index that is not disabled. The key columns (column IDs) are in key sequence.</summary>
public sealed record AnalysedIndex(int ObjectId, IReadOnlyList<int> KeyColumnIds, bool IsPrimaryKey);

/// <summary>A foreign key: child (referencing) table → parent (referenced) table, with the column pairs in sequence.</summary>
public sealed record AnalysedForeignKey(string Name, int ChildId, int ParentId, IReadOnlyList<(int Child, int Parent)> Columns,
    bool NotTrusted, bool Disabled, bool CascadeDelete, bool CascadeUpdate)
{
    public bool IsSelf => ChildId == ParentId;
}

/// <summary>
/// All data that the database analysis window has, from one catalog read. It is read-only. Leave out makes a smaller copy.
/// </summary>
public sealed class DatabasePicture(IReadOnlyList<AnalysedTable> tables, IReadOnlyList<AnalysedForeignKey> foreignKeys,
    IReadOnlyList<AnalysedIndex> indexes)
{
    private readonly Dictionary<int, AnalysedTable> _byId = tables.ToDictionary(t => t.ObjectId);

    public IReadOnlyList<AnalysedTable> Tables { get; } = tables;
    public IReadOnlyList<AnalysedForeignKey> ForeignKeys { get; } = foreignKeys;
    public IReadOnlyList<AnalysedIndex> Indexes { get; } = indexes;

    public AnalysedTable? Table(int objectId) => _byId.GetValueOrDefault(objectId);

    public IReadOnlyList<string> Schemas =>
        Tables.Select(t => t.Schema).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
}
