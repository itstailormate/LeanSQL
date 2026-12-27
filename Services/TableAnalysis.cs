using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

public sealed record TableOverview(
    long Rows, int Partitions, long ReservedKb, long DataKb, long IndexKb,
    DateTime Created, DateTime SchemaChanged, string? Temporal);

/// <summary>A column of the analyzed table. The profile fields stay null until "Profile columns" runs.</summary>
public sealed record ColumnDetail(
    int Ordinal, string Name, string Type, bool Nullable, bool IsPrimaryKey, string? References,
    bool IsIdentity, string? Default, string? Computed)
{
    /// <summary>The type without its length. For a type of the user (CREATE TYPE dbo.Flag FROM bit), it is the type behind it.</summary>
    public required string BaseType { get; init; }

    /// <summary>varchar(max) and the like: one value can have 2 GB.</summary>
    public bool IsMax { get; init; }

    /// <summary>SQL Server can group by the column. Thus, it has top values.</summary>
    public bool Comparable => TableAnalysis.IsComparable(BaseType);

    /// <summary>The profile has distinct, min and max. For a (max) column, SQL Server would copy all its texts to tempdb.</summary>
    public bool HasRange => Comparable && !IsMax;

    public long? NullCount { get; init; }
    public double? NullPercent { get; init; }
    public long? DistinctCount { get; init; }
    public string? Min { get; init; }
    public string? Max { get; init; }

    public string NullableText => Nullable ? "yes" : "";

    public string Key => (IsPrimaryKey ? "PK" : "") + (IsPrimaryKey && References != null ? ", " : "") +
                         (References != null ? $"FK → {References}" : "");

    /// <summary>The identity, default or computed definition (the one that applies).</summary>
    public string? Extra => IsIdentity ? "identity" : Computed != null ? $"= {Computed}" : Default;
}

public sealed record IndexDetail(string Name, string Type, bool Unique, bool PrimaryKey, string KeyColumns, string? Included, string? Filter)
{
    public string UniqueText => PrimaryKey ? "primary key" : Unique ? "unique" : "";
}

public sealed record ForeignKeyDetail(string Name, bool Outgoing, string FromTable, string FromColumns, string ToTable, string ToColumns)
{
    public string Direction => Outgoing ? "references" : "referenced by";
    public string Description => Outgoing
        ? $"({FromColumns}) → {ToTable} ({ToColumns})"
        : $"{FromTable} ({FromColumns}) → ({ToColumns})";
}

public sealed record TableAnalysisResult(
    TableOverview Overview, IReadOnlyList<ColumnDetail> Columns,
    IReadOnlyList<IndexDetail> Indexes, IReadOnlyList<ForeignKeyDetail> ForeignKeys);

public sealed record ProfileResult(long RowsScanned, IReadOnlyList<ColumnDetail> Columns);

public sealed record TopValue(string? Value, long Count, double Percent);

/// <summary>
/// Facts about one table. They come from the catalog (immediately, with no table scan) and, if the user asks, from the
/// data (profiling). Row counts and sizes come from sys.partitions and sys.allocation_units. These need no special
/// permissions.
/// </summary>
public static class TableAnalysis
{
    // Types that you cannot compare, sort or group. These types get no distinct, min, max or top values.
    private static readonly HashSet<string> NotComparable = new(StringComparer.OrdinalIgnoreCase)
        { "text", "ntext", "image", "xml", "json", "vector", "geography", "geometry", "hierarchyid", NetType };

    /// <summary>A type of the user that is written in .NET. There is no type of SQL Server behind it.</summary>
    private const string NetType = "clr";

    internal static bool IsComparable(string type) => !NotComparable.Contains(type);

    private const int MaxShownChars = 200;

    private const long LargeTable = 1_000_000;

    /// <summary>The app asks before it profiles all rows of a large table: SQL Server sorts the values of each column in tempdb.</summary>
    internal static bool MustAsk(long rows, int? sampleRows) => sampleRows == null && rows > LargeTable;

    /// <summary>
    /// The facts from the catalog. It must also run on SQL Server 2014: no STRING_AGG, and no columns that came later. A server that does
    /// not know a property returns NULL for it.
    /// </summary>
    internal const string LoadSql = """
        DECLARE @id int = OBJECT_ID(@name);

        SELECT
            (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = @id AND p.index_id IN (0, 1)),
            (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = @id AND p.index_id IN (0, 1)),
            (SELECT SUM(a.total_pages) FROM sys.partitions p JOIN sys.allocation_units a ON a.container_id = p.partition_id WHERE p.object_id = @id),
            (SELECT SUM(a.used_pages) FROM sys.partitions p JOIN sys.allocation_units a ON a.container_id = p.partition_id WHERE p.object_id = @id AND p.index_id IN (0, 1)),
            (SELECT SUM(a.used_pages) FROM sys.partitions p JOIN sys.allocation_units a ON a.container_id = p.partition_id WHERE p.object_id = @id AND p.index_id > 1),
            t.create_date, t.modify_date,
            CASE OBJECTPROPERTY(@id, 'TableTemporalType') WHEN 1 THEN N'HISTORY_TABLE' WHEN 2 THEN N'SYSTEM_VERSIONED_TEMPORAL_TABLE' END
        FROM sys.tables t WHERE t.object_id = @id;

        SELECT c.column_id, c.name, ty.name, c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity,
               dc.definition, cc.definition,
               CAST(CASE WHEN EXISTS (
                    SELECT 1 FROM sys.index_columns ic
                    JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                    WHERE i.is_primary_key = 1 AND ic.object_id = c.object_id AND ic.column_id = c.column_id)
               THEN 1 ELSE 0 END AS bit),
               (SELECT TOP (1) OBJECT_SCHEMA_NAME(f.referenced_object_id) + '.' + OBJECT_NAME(f.referenced_object_id)
                               + '.' + COL_NAME(f.referenced_object_id, f.referenced_column_id)
                FROM sys.foreign_key_columns f
                WHERE f.parent_object_id = c.object_id AND f.parent_column_id = c.column_id),
               CASE WHEN ty.is_user_defined = 1 THEN TYPE_NAME(ty.system_type_id) ELSE ty.name END
        FROM sys.columns c
        JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
        LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
        WHERE c.object_id = @id
        ORDER BY c.column_id;

        SELECT ISNULL(i.name, '(heap)'), i.type_desc, i.is_unique, i.is_primary_key,
               ISNULL(STUFF((SELECT ', ' + COL_NAME(ic.object_id, ic.column_id) + CASE WHEN ic.is_descending_key = 1 THEN ' DESC' ELSE '' END
                             FROM sys.index_columns ic
                             WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0 AND ic.key_ordinal > 0
                             ORDER BY ic.key_ordinal
                             FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, ''), ''),
               STUFF((SELECT ', ' + COL_NAME(ic.object_id, ic.column_id)
                      FROM sys.index_columns ic
                      WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1
                      ORDER BY ic.index_column_id
                      FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, ''),
               i.filter_definition
        FROM sys.indexes i
        WHERE i.object_id = @id
        ORDER BY i.index_id;

        SELECT fk.name,
               CAST(CASE WHEN fk.parent_object_id = @id THEN 1 ELSE 0 END AS bit),
               OBJECT_SCHEMA_NAME(fk.parent_object_id) + '.' + OBJECT_NAME(fk.parent_object_id),
               STUFF((SELECT ', ' + COL_NAME(k.parent_object_id, k.parent_column_id)
                      FROM sys.foreign_key_columns k
                      WHERE k.constraint_object_id = fk.object_id
                      ORDER BY k.constraint_column_id
                      FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, ''),
               OBJECT_SCHEMA_NAME(fk.referenced_object_id) + '.' + OBJECT_NAME(fk.referenced_object_id),
               STUFF((SELECT ', ' + COL_NAME(k.referenced_object_id, k.referenced_column_id)
                      FROM sys.foreign_key_columns k
                      WHERE k.constraint_object_id = fk.object_id
                      ORDER BY k.constraint_column_id
                      FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '')
        FROM sys.foreign_keys fk
        WHERE fk.parent_object_id = @id OR fk.referenced_object_id = @id
        ORDER BY CASE WHEN fk.parent_object_id = @id THEN 0 ELSE 1 END, fk.name;
        """;

    public static async Task<TableAnalysisResult> LoadAsync(ServerSession session, string database, string schema, string table, CancellationToken ct)
    {
        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand(LoadSql, conn);
        cmd.Parameters.AddWithValue("@name", Metadata.Quote(schema) + "." + Metadata.Quote(table));
        await using var r = await cmd.ExecuteReaderAsync(ct);

        if (!await r.ReadAsync(ct)) throw new InvalidOperationException($"Table {schema}.{table} was not found (it may have been dropped or renamed).");
        var overview = new TableOverview(
            Rows: r.IsDBNull(0) ? 0 : r.GetInt64(0),
            Partitions: r.GetInt32(1),
            ReservedKb: (r.IsDBNull(2) ? 0 : r.GetInt64(2)) * 8,
            DataKb: (r.IsDBNull(3) ? 0 : r.GetInt64(3)) * 8,
            IndexKb: (r.IsDBNull(4) ? 0 : r.GetInt64(4)) * 8,
            Created: r.GetDateTime(5),
            SchemaChanged: r.GetDateTime(6),
            Temporal: r.IsDBNull(7) ? null : r.GetString(7).Replace('_', ' ').ToLowerInvariant());

        await r.NextResultAsync(ct);
        var columns = new List<ColumnDetail>();
        while (await r.ReadAsync(ct))
        {
            var typeName = r.GetString(2);
            columns.Add(new ColumnDetail(
                Ordinal: r.GetInt32(0),
                Name: r.GetString(1),
                Type: Metadata.FormatType(typeName, r.GetInt16(3), r.GetByte(4), r.GetByte(5)),
                Nullable: r.GetBoolean(6),
                IsPrimaryKey: r.GetBoolean(10),
                References: r.IsDBNull(11) ? null : r.GetString(11),
                IsIdentity: r.GetBoolean(7),
                Default: r.IsDBNull(8) ? null : r.GetString(8),
                Computed: r.IsDBNull(9) ? null : r.GetString(9))
            {
                BaseType = r.IsDBNull(12) ? NetType : r.GetString(12),
                IsMax = r.GetInt16(3) == -1
            });
        }

        await r.NextResultAsync(ct);
        var indexes = new List<IndexDetail>();
        while (await r.ReadAsync(ct))
        {
            indexes.Add(new IndexDetail(
                Name: r.GetString(0),
                Type: r.GetString(1).Replace('_', ' ').ToLowerInvariant(),
                Unique: r.GetBoolean(2),
                PrimaryKey: r.GetBoolean(3),
                KeyColumns: r.GetString(4),
                Included: r.IsDBNull(5) ? null : r.GetString(5),
                Filter: r.IsDBNull(6) ? null : r.GetString(6)));
        }

        await r.NextResultAsync(ct);
        var foreignKeys = new List<ForeignKeyDetail>();
        while (await r.ReadAsync(ct))
        {
            foreignKeys.Add(new ForeignKeyDetail(
                r.GetString(0), r.GetBoolean(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));
        }

        return new TableAnalysisResult(overview, columns, indexes, foreignKeys);
    }

    /// <summary>
    /// The null count, distinct count, min and max for each column.
    /// <paramref name="sampleRows"/> limits the scan to the first N rows as stored (fast). If null, the scan reads the full table.
    /// </summary>
    public static async Task<ProfileResult> ProfileAsync(ServerSession session, string database, string schema, string table,
        IReadOnlyList<ColumnDetail> columns, int? sampleRows, CancellationToken ct)
    {
        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync(ct);
        await using var r = await ReadAsync(conn, sampleRows, source => ProfileSql(columns, source), schema, table, columns, ct);
        await r.ReadAsync(ct);

        var rows = r.GetInt64(0);
        var profiled = new List<ColumnDetail>(columns.Count);
        var i = 1;
        foreach (var c in columns)
        {
            var nulls = r.IsDBNull(i) ? 0 : r.GetInt64(i); // NULL only if the table is empty
            i++;
            var p = c with { NullCount = nulls, NullPercent = rows == 0 ? 0 : 100.0 * nulls / rows };
            if (c.HasRange)
            {
                p = p with
                {
                    DistinctCount = r.GetInt64(i),
                    Min = Shorten(ValueFormat.Of(r, i + 1)),
                    Max = Shorten(ValueFormat.Of(r, i + 2))
                };
                i += 3;
            }
            profiled.Add(p);
        }
        return new ProfileResult(rows, profiled);
    }

    internal static string ProfileSql(IReadOnlyList<ColumnDetail> columns, string source)
    {
        var parts = new List<string> { "COUNT_BIG(*)" };
        foreach (var c in columns)
        {
            var col = Metadata.Quote(c.Name);
            parts.Add($"SUM(CAST(CASE WHEN {col} IS NULL THEN 1 ELSE 0 END AS bigint))");
            if (!c.HasRange) continue;
            var comparable = c.BaseType == "bit" ? $"CAST({col} AS tinyint)" : col; // MIN and MAX do not accept bit
            parts.Add($"COUNT_BIG(DISTINCT {col})");
            parts.Add($"MIN({comparable})");
            parts.Add($"MAX({comparable})");
        }
        return $"SELECT {string.Join(",\n", parts)}\nFROM {source};";
    }

    /// <summary>The most frequent values of one column (the sample rule is the same as for profiling).</summary>
    public static async Task<IReadOnlyList<TopValue>> TopValuesAsync(ServerSession session, string database, string schema, string table,
        ColumnDetail column, int? sampleRows, int top, CancellationToken ct)
    {
        var col = Metadata.Quote(column.Name);
        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync(ct);
        await using var r = await ReadAsync(conn, sampleRows, source => $"""
            SELECT TOP ({top}) {col}, COUNT_BIG(*) AS n, SUM(COUNT_BIG(*)) OVER () AS total
            FROM {source}
            GROUP BY {col}
            ORDER BY n DESC;
            """, schema, table, [column], ct);

        var values = new List<TopValue>();
        while (await r.ReadAsync(ct))
        {
            var count = r.GetInt64(1);
            var total = r.GetInt64(2);
            values.Add(new TopValue(Shorten(ValueFormat.Of(r, 0)), count, total == 0 ? 0 : 100.0 * count / total));
        }
        return values;
    }

    /// <summary>Runs a query on the table or on its sample. <paramref name="sql"/> gets the FROM clause.</summary>
    private static Task<SqlDataReader> ReadAsync(SqlConnection conn, int? sampleRows, Func<string, string> sql, string schema, string table,
        IReadOnlyList<ColumnDetail> columns, CancellationToken ct) => WithHintAsync(sampleRows, async hint =>
    {
        var cmd = new SqlCommand(sql(Source(schema, table, columns, sampleRows, hint)), conn) { CommandTimeout = 0 }; // the open reader still uses it
        if (sampleRows is { } n) cmd.Parameters.AddWithValue("@sample", n);
        return await cmd.ExecuteReaderAsync(ct);
    }, canRetry: () => !ct.IsCancellationRequested && conn.State == ConnectionState.Open);

    /// <summary>
    /// The FROM clause: the table, or its first @sample rows as stored. Without the hint, SQL Server can read an index on the column. That
    /// index is sorted, and then the sample has only the lowest values. INDEX(0) is a scan of the table itself. The sample names its columns,
    /// because * leaves out the hidden columns of a temporal table.
    /// </summary>
    internal static string Source(string schema, string table, IReadOnlyList<ColumnDetail> columns, int? sampleRows, bool hint)
    {
        var name = Metadata.Quote(schema) + "." + Metadata.Quote(table);
        if (sampleRows == null) return $"{name} AS s";
        var names = string.Join(", ", columns.Select(c => Metadata.Quote(c.Name)));
        return $"(SELECT TOP (@sample) {names} FROM {name}{(hint ? " WITH (INDEX(0))" : "")}) AS s";
    }

    /// <summary>Reads a sample with the hint. Some tables refuse it, for example memory-optimized tables: then one more try without it.</summary>
    /// <param name="canRetry">False after a cancel or a lost connection. The query must not start again.</param>
    internal static async Task<T> WithHintAsync<T>(int? sampleRows, Func<bool, Task<T>> read, Func<bool> canRetry)
    {
        if (sampleRows == null) return await read(false);
        try { return await read(true); }
        catch (DbException) when (canRetry()) { return await read(false); }
    }

    private static string? Shorten(string? value) =>
        value is { Length: > MaxShownChars } ? value[..MaxShownChars] + "…" : value;
}
