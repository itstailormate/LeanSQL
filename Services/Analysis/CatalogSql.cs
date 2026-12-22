namespace LeanSQL.Services.Analysis;

/// <summary>
/// The one catalog read of the database analysis window (four result sets), and the text that Open query shows. The two come from
/// one copy of the column query (one row for each column). The window version has three changes. It has no schema
/// filter (Leave out does that in the window).
/// Filtered unique indexes are not keys. It adds object_id to join the other sets. A key column is a key column
/// of a live index. INCLUDE columns, partitioning columns, disabled indexes and hypothetical (Tuning Advisor) indexes
/// are not keys. The read has no ORDER BY
/// (the window sorts the data). Open query keeps its ORDER BY.
/// </summary>
public static class CatalogSql
{
    private const string ColumnList = """
            s.name                                         AS table_schema,
            t.name                                         AS table_name,
            LEFT(t.name, CHARINDEX('_', t.name + '_') - 1) AS app_prefix,
            c.column_id                                    AS ordinal_position,
            c.name                                         AS column_name,
            ty.name                                        AS data_type,
            c.max_length,
            c.is_nullable,
            CASE WHEN k.column_id IS NOT NULL THEN 1 ELSE 0 END AS in_pk_or_unique_index,
            rc.row_count
        """;

    private const string ColumnSource = """
        FROM sys.tables t
        JOIN sys.schemas s  ON s.schema_id = t.schema_id
        JOIN sys.columns c  ON c.object_id = t.object_id
        JOIN sys.types   ty ON ty.user_type_id = c.user_type_id
        LEFT JOIN (
            SELECT DISTINCT ic.object_id, ic.column_id
            FROM sys.indexes i
            JOIN sys.index_columns ic
              ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            WHERE (i.is_primary_key = 1 OR i.is_unique = 1) AND i.has_filter = 0
              AND i.is_disabled = 0 AND i.is_hypothetical = 0 AND ic.key_ordinal > 0
        ) k ON k.object_id = t.object_id AND k.column_id = c.column_id
        LEFT JOIN (
            SELECT object_id, SUM(rows) AS row_count
            FROM sys.partitions
            WHERE index_id IN (0, 1)
            GROUP BY object_id
        ) rc ON rc.object_id = t.object_id
        WHERE t.is_ms_shipped = 0
        """;

    public const string Read = $"""
        SELECT
            t.object_id,
        {ColumnList}
        {ColumnSource};

        SELECT t.object_id, SUM(a.total_pages), SUM(a.used_pages)
        FROM sys.tables t
        JOIN sys.partitions p        ON p.object_id = t.object_id
        JOIN sys.allocation_units a  ON a.container_id = p.partition_id
        WHERE t.is_ms_shipped = 0
        GROUP BY t.object_id;

        SELECT fk.name, fk.parent_object_id, fk.referenced_object_id, fkc.constraint_column_id,
               fkc.parent_column_id, fkc.referenced_column_id, fk.is_not_trusted, fk.is_disabled,
               CAST(fk.delete_referential_action AS tinyint), CAST(fk.update_referential_action AS tinyint)
        FROM sys.foreign_keys fk
        JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.tables t ON t.object_id = fk.parent_object_id
        JOIN sys.tables r ON r.object_id = fk.referenced_object_id
        WHERE t.is_ms_shipped = 0 AND r.is_ms_shipped = 0;

        SELECT i.object_id, i.index_id, ISNULL(i.name, ''), ic.key_ordinal, ic.column_id, i.is_primary_key, i.is_unique, i.has_filter
        FROM sys.indexes i
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        JOIN sys.tables t ON t.object_id = i.object_id
        WHERE t.is_ms_shipped = 0 AND i.is_disabled = 0 AND i.is_hypothetical = 0
          AND ic.key_ordinal > 0 AND ic.is_included_column = 0;
        """;

    /// <summary>
    /// The column query in the form for a person: it keeps its ORDER BY, has no schema filter, and does not count
    /// filtered unique indexes.
    /// </summary>
    public const string OpenQuery = $"""
        -- Database Analyzer: one row per column (the window leaves out schemas itself; add a filter here if you want one)
        SELECT
        {ColumnList}
        {ColumnSource}
        ORDER BY app_prefix, table_name, ordinal_position;
        """;
}
