using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>The catalog queries for the object explorer. Each call uses a pooled connection for a short time.</summary>
public static class Metadata
{
    public sealed record DatabaseInfo(string Name, bool IsSystem, string State);
    public sealed record ObjectInfo(string Schema, string Name);
    public sealed record ColumnInfo(string Name, string Type, bool Nullable, bool IsPrimaryKey, bool IsForeignKey);

    public enum ObjectKind { Table, View, Procedure, Function }

    public static Task<List<DatabaseInfo>> GetDatabasesAsync(ServerSession session) => session.QueryAsync(null,
        "SELECT name, database_id, state_desc FROM sys.databases ORDER BY name;",
        r => new DatabaseInfo(r.GetString(0), r.GetInt32(1) <= 4, r.GetString(2)));

    /// <summary>The compatibility level of the database, for example 150. Null if the login cannot see it.</summary>
    public static async Task<int?> GetCompatibilityLevelAsync(ServerSession session, string database)
    {
        var levels = await session.QueryAsync(database,
            "SELECT CAST(compatibility_level AS int) FROM sys.databases WHERE name = DB_NAME();", r => r.GetInt32(0));
        return levels.Count > 0 ? levels[0] : null;
    }

    /// <summary>The collations of the server (for COLLATE). The default collation is first.</summary>
    public static Task<List<string>> GetCollationsAsync(ServerSession session) => session.QueryAsync(null, """
        SELECT name FROM sys.fn_helpcollations()
        ORDER BY CASE WHEN name = CAST(SERVERPROPERTY('Collation') AS sysname) THEN 0 ELSE 1 END, name;
        """, r => r.GetString(0));

    /// <summary>Synonyms. Queries use them in place of tables and views.</summary>
    public static Task<List<ObjectInfo>> GetSynonymsAsync(ServerSession session, string database) => session.QueryAsync(database,
        "SELECT SCHEMA_NAME(schema_id), name FROM sys.synonyms ORDER BY 1, 2;", ReadObject);

    private static ObjectInfo ReadObject(SqlDataReader r) => new(r.GetString(0), r.GetString(1));

    public static Task<List<ObjectInfo>> GetObjectsAsync(ServerSession session, string database, ObjectKind kind)
    {
        var source = kind switch
        {
            ObjectKind.Table => "sys.tables o",
            ObjectKind.View => "sys.views o",
            ObjectKind.Procedure => "sys.procedures o",
            _ => "sys.objects o"
        };
        var filter = kind == ObjectKind.Function ? "WHERE o.type IN ('FN','IF','TF','FS','FT')" : "";
        var sql = $"SELECT s.name, o.name FROM {source} JOIN sys.schemas s ON s.schema_id = o.schema_id {filter} ORDER BY s.name, o.name;";
        return session.QueryAsync(database, sql, ReadObject);
    }

    public static Task<List<ColumnInfo>> GetColumnsAsync(ServerSession session, string database, string schema, string name)
    {
        const string sql = """
            SELECT c.name, t.name, c.max_length, c.precision, c.scale, c.is_nullable,
                   CAST(CASE WHEN EXISTS (
                        SELECT 1 FROM sys.index_columns ic
                        JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                        WHERE i.is_primary_key = 1 AND ic.object_id = c.object_id AND ic.column_id = c.column_id)
                   THEN 1 ELSE 0 END AS bit),
                   CAST(CASE WHEN EXISTS (
                        SELECT 1 FROM sys.foreign_key_columns f
                        WHERE f.parent_object_id = c.object_id AND f.parent_column_id = c.column_id)
                   THEN 1 ELSE 0 END AS bit)
            FROM sys.all_columns c
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            WHERE c.object_id = OBJECT_ID(@name)
            ORDER BY c.column_id;
            """;

        return session.QueryAsync(database, sql, r => new ColumnInfo(
            r.GetString(0), FormatType(r.GetString(1), r.GetInt16(2), r.GetByte(3), r.GetByte(4)),
            r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7)), TwoPartName(schema, name));
    }

    public sealed record ForeignKey(string FromSchema, string FromTable, string ToSchema, string ToTable,
        IReadOnlyList<(string From, string To)> Columns);

    /// <summary>The foreign keys from or to a table (for the joins that the query builder suggests).</summary>
    public static async Task<List<ForeignKey>> GetForeignKeysAsync(ServerSession session, string database, string schema, string name)
    {
        const string sql = """
            SELECT fk.object_id,
                   OBJECT_SCHEMA_NAME(fk.parent_object_id), OBJECT_NAME(fk.parent_object_id),
                   OBJECT_SCHEMA_NAME(fk.referenced_object_id), OBJECT_NAME(fk.referenced_object_id),
                   COL_NAME(k.parent_object_id, k.parent_column_id), COL_NAME(k.referenced_object_id, k.referenced_column_id)
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns k ON k.constraint_object_id = fk.object_id
            WHERE fk.parent_object_id = OBJECT_ID(@name) OR fk.referenced_object_id = OBJECT_ID(@name)
            ORDER BY fk.object_id, k.constraint_column_id;
            """;

        var rows = await session.QueryAsync(database, sql, r => (
            Id: r.GetInt32(0), FromSchema: r.GetString(1), FromTable: r.GetString(2), ToSchema: r.GetString(3), ToTable: r.GetString(4),
            FromCol: r.GetString(5), ToCol: r.GetString(6)), TwoPartName(schema, name));

        return rows.GroupBy(x => x.Id)
            .Select(g => new ForeignKey(g.First().FromSchema, g.First().FromTable, g.First().ToSchema, g.First().ToTable,
                g.Select(x => (x.FromCol, x.ToCol)).ToList()))
            .ToList();
    }

    public static string Quote(string identifier) => "[" + identifier.Replace("]", "]]") + "]";

    /// <summary>[schema].[name], quoted for SQL.</summary>
    public static string TwoPartName(string schema, string name) => $"{Quote(schema)}.{Quote(name)}";

    /// <summary>"Select top 1000 rows": the given columns (quoted), or * if there are no columns.</summary>
    public static string SelectTop(string schema, string name, IReadOnlyCollection<string>? columns = null)
    {
        var list = columns is { Count: > 0 } ? string.Join(", ", columns.Select(Quote)) : "*";
        return $"SELECT TOP (1000) {list}\nFROM {TwoPartName(schema, name)};\n";
    }

    internal static string FormatType(string type, short maxLength, byte precision, byte scale) => type switch
    {
        "varchar" or "char" or "varbinary" or "binary" => $"{type}({(maxLength == -1 ? "max" : maxLength.ToString())})",
        "nvarchar" or "nchar" => $"{type}({(maxLength == -1 ? "max" : (maxLength / 2).ToString())})",
        "decimal" or "numeric" => $"{type}({precision},{scale})",
        "datetime2" or "time" or "datetimeoffset" => $"{type}({scale})",
        _ => type
    };
}
