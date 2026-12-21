using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>Catalog queries behind the object explorer. Each call uses a short-lived pooled connection.</summary>
public static class Metadata
{
    public sealed record DatabaseInfo(string Name, bool IsSystem, string State);
    public sealed record ObjectInfo(string Schema, string Name);
    public sealed record ColumnInfo(string Name, string Type, bool Nullable, bool IsPrimaryKey, bool IsForeignKey);

    public enum ObjectKind { Table, View, Procedure, Function }

    public static async Task<List<DatabaseInfo>> GetDatabasesAsync(ServerSession session)
    {
        const string sql = "SELECT name, database_id, state_desc FROM sys.databases ORDER BY name;";
        var list = new List<DatabaseInfo>();
        await using var conn = session.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new DatabaseInfo(r.GetString(0), r.GetInt32(1) <= 4, r.GetString(2)));
        return list;
    }

    /// <summary>The server's collations (for COLLATE), its default first.</summary>
    public static async Task<List<string>> GetCollationsAsync(ServerSession session)
    {
        const string sql = "SELECT CAST(SERVERPROPERTY('Collation') AS sysname); SELECT name FROM sys.fn_helpcollations() ORDER BY name;";
        var list = new List<string>();
        await using var conn = session.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        if (await r.ReadAsync() && !r.IsDBNull(0)) list.Add(r.GetString(0));
        await r.NextResultAsync();
        while (await r.ReadAsync())
            if (!list.Contains(r.GetString(0))) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>Synonyms (they stand in for tables and views in queries).</summary>
    public static async Task<List<ObjectInfo>> GetSynonymsAsync(ServerSession session, string database)
    {
        const string sql = "SELECT SCHEMA_NAME(schema_id), name FROM sys.synonyms ORDER BY 1, 2;";
        var list = new List<ObjectInfo>();
        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(new ObjectInfo(r.GetString(0), r.GetString(1)));
        return list;
    }

    public static async Task<List<ObjectInfo>> GetObjectsAsync(ServerSession session, string database, ObjectKind kind)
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

        var list = new List<ObjectInfo>();
        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new ObjectInfo(r.GetString(0), r.GetString(1)));
        return list;
    }

    public static async Task<List<ColumnInfo>> GetColumnsAsync(ServerSession session, string database, string schema, string name)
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
            FROM sys.columns c
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            WHERE c.object_id = OBJECT_ID(@name)
            ORDER BY c.column_id;
            """;

        var list = new List<ColumnInfo>();
        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@name", Quote(schema) + "." + Quote(name));
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var type = FormatType(r.GetString(1), r.GetInt16(2), r.GetByte(3), r.GetByte(4));
            list.Add(new ColumnInfo(r.GetString(0), type, r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7)));
        }
        return list;
    }

    public sealed record ForeignKey(string FromSchema, string FromTable, string ToSchema, string ToTable,
        IReadOnlyList<(string From, string To)> Columns);

    /// <summary>Foreign keys from or to a table (for the query builder's suggested joins).</summary>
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

        var rows = new List<(int Id, string FromSchema, string FromTable, string ToSchema, string ToTable, string FromCol, string ToCol)>();
        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@name", Quote(schema) + "." + Quote(name));
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            rows.Add((r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)));

        return rows.GroupBy(x => x.Id)
            .Select(g => new ForeignKey(g.First().FromSchema, g.First().FromTable, g.First().ToSchema, g.First().ToTable,
                g.Select(x => (x.FromCol, x.ToCol)).ToList()))
            .ToList();
    }

    public static string Quote(string identifier) => "[" + identifier.Replace("]", "]]") + "]";

    /// <summary>[schema].[name], quoted for SQL.</summary>
    public static string TwoPartName(string schema, string name) => $"{Quote(schema)}.{Quote(name)}";

    /// <summary>"Select top 1000 rows": the given columns (quoted), or * when there are none.</summary>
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
