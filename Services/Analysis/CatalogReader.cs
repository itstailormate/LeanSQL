using Microsoft.Data.SqlClient;

namespace LeanSQL.Services.Analysis;

/// <summary>
/// Runs <see cref="CatalogSql.Read"/> on a connection opened in the database. Never use USE, because Azure SQL Database
/// does not accept it.
/// </summary>
public static class CatalogReader
{
    public static async Task<DatabasePicture> ReadAsync(ServerSession session, string database, CancellationToken ct)
    {
        var columns = new List<ColumnRow>();
        var sizes = new List<SizeRow>();
        var fks = new List<FkRow>();
        var indexes = new List<IndexColumnRow>();

        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand(CatalogSql.Read, conn) { CommandTimeout = 0 };
        await using var r = await cmd.ExecuteReaderAsync(ct);

        while (await r.ReadAsync(ct))
            columns.Add(new ColumnRow(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetString(5),
                r.GetString(6), r.GetInt16(7), r.GetBoolean(8), r.GetInt32(9) == 1, r.IsDBNull(10) ? null : r.GetInt64(10)));

        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            sizes.Add(new SizeRow(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2)));

        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            fks.Add(new FkRow(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5),
                r.GetBoolean(6), r.GetBoolean(7), r.GetByte(8), r.GetByte(9)));

        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            indexes.Add(new IndexColumnRow(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetByte(3), r.GetInt32(4),
                r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7)));

        return PictureBuilder.Build(session.Server, database, columns, sizes, fks, indexes);
    }
}
