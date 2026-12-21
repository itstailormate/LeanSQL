namespace LeanSQL.Services.Analysis;

/// <summary>One column of a table, as the catalog read lists it.</summary>
public sealed record AnalysedColumn(int Ordinal, string Name, string DataType, short MaxLength, bool Nullable, bool InKey)
{
    /// <summary>varchar(max), nvarchar(max), varbinary(max), xml and the like: max_length is -1.</summary>
    public bool IsMax => MaxLength == -1;
}

/// <summary>A user table with its columns, row count and size (KB).</summary>
public sealed record AnalysedTable(int ObjectId, string Schema, string Name, string Prefix, long Rows, long ReservedKb,
    long UsedKb, IReadOnlyList<AnalysedColumn> Columns)
{
    /// <summary>A primary key or non-filtered unique index exists (some column is in one).</summary>
    public bool HasKey => Columns.Any(c => c.InKey);

    /// <summary>schema.name for display (not quoted).</summary>
    public string FullName => $"{Schema}.{Name}";

    /// <summary>Declared row size in bytes: max_length over the columns that aren't (max).</summary>
    public int DeclaredWidth => Columns.Where(c => !c.IsMax).Sum(c => (int)c.MaxLength);

    public int MaxColumns => Columns.Count(c => c.IsMax);

    public AnalysedColumn? Column(int columnId) => Columns.FirstOrDefault(c => c.Ordinal == columnId);
}

/// <summary>A non-disabled index; key columns (column ids) in key order.</summary>
public sealed record AnalysedIndex(int ObjectId, string Name, IReadOnlyList<int> KeyColumnIds, bool IsPrimaryKey,
    bool IsUnique, bool HasFilter);

/// <summary>A foreign key: child (referencing) table → parent (referenced) table, column pairs in order.</summary>
public sealed record AnalysedForeignKey(string Name, int ChildId, int ParentId, IReadOnlyList<(int Child, int Parent)> Columns,
    bool NotTrusted, bool Disabled, bool CascadeDelete, bool CascadeUpdate)
{
    public bool IsSelf => ChildId == ParentId;
}

/// <summary>
/// Everything the database analysis window knows, from one catalog read. Read-only; Leave out makes a narrowed copy.
/// </summary>
public sealed record DatabasePicture(string Server, string Database, IReadOnlyList<AnalysedTable> Tables,
    IReadOnlyList<AnalysedForeignKey> ForeignKeys, IReadOnlyList<AnalysedIndex> Indexes)
{
    // Built on first use; tied to the Tables list it was built from, because `with` (Leave out) copies this field too.
    // One reference, so a background thread reads either the old cache or the new one, never half of one.
    private sealed record IdCache(IReadOnlyList<AnalysedTable> For, Dictionary<int, AnalysedTable> Map);
    private IdCache? _byId;

    public AnalysedTable? Table(int objectId)
    {
        var cache = _byId;
        if (cache == null || !ReferenceEquals(cache.For, Tables))
            _byId = cache = new IdCache(Tables, Tables.ToDictionary(t => t.ObjectId));
        return cache.Map.GetValueOrDefault(objectId);
    }

    public IReadOnlyList<string> Schemas =>
        Tables.Select(t => t.Schema).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static DatabasePicture Empty(string server, string database) => new(server, database, [], [], []);
}
