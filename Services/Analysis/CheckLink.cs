using System.Globalization;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services.Analysis;

public sealed record CheckLinkResult(int Sampled, int Found)
{
    public double Percent => Sampled == 0 ? 0 : 100.0 * Found / Sampled;
}

/// <summary>
/// Check this link. The check takes the first <see cref="SampleSize"/> non-NULL values of the child column of a guessed
/// link, and counts how many are
/// in the parent key. It uses the first values, not distinct values, because DISTINCT can cause a full scan of a large fact table.
/// </summary>
public static class CheckLink
{
    public const int SampleSize = 1000;

    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase) { "char", "varchar", "nchar", "nvarchar" };

    public static string Sql(DatabasePicture p, GuessedLink link)
    {
        var child = p.Table(link.ChildId)!;
        var parent = p.Table(link.ParentId)!;
        var childColumn = child.Column(link.ChildColumn)!;
        var col = Metadata.Quote(childColumn.Name);
        var key = Metadata.Quote(parent.Column(link.ParentColumn)!.Name);
        // You cannot compare two text columns with different collations directly (error 468). Compare the two in the
        // collation of the database.
        // Use OUTER APPLY + TOP (1). SQL Server does not accept an aggregate over EXISTS (error 130). Also, if a
        // parent key occurs more than one time
        // (history tables with a key on EndDate + ID), the check must count each value only one time.
        var collate = TextTypes.Contains(childColumn.DataType) ? " COLLATE DATABASE_DEFAULT" : "";
        return $"""
            WITH v AS (
                SELECT TOP ({SampleSize}) {col} AS value
                FROM {Metadata.TwoPartName(child.Schema, child.Name)}
                WHERE {col} IS NOT NULL
            )
            SELECT COUNT(*), COUNT(hit.found)
            FROM v
            OUTER APPLY (SELECT TOP (1) 1 AS found
                         FROM {Metadata.TwoPartName(parent.Schema, parent.Name)} AS p
                         WHERE p.{key}{collate} = v.value{collate}) AS hit;
            """;
    }

    /// <summary>"987 of the first 1,000 values found in Orders.ID · 98.7%", or a message that the column had no values to check.</summary>
    public static string Describe(DatabasePicture p, GuessedLink link, CheckLinkResult r)
    {
        var child = p.Table(link.ChildId)!;
        var parent = p.Table(link.ParentId)!;
        if (r.Sampled == 0) return $"No non-NULL values in {child.Name}.{child.Column(link.ChildColumn)!.Name}";
        return string.Format(CultureInfo.InvariantCulture, "{0:N0} of the first {1:N0} values found in {2}.{3} · {4:0.0}%",
            r.Found, r.Sampled, parent.Name, parent.Column(link.ParentColumn)!.Name, r.Percent);
    }

    public static async Task<CheckLinkResult> RunAsync(ServerSession session, string database, DatabasePicture p, GuessedLink link,
        CancellationToken ct)
    {
        await using var conn = session.CreateConnection(database);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand(Sql(p, link), conn) { CommandTimeout = 0 };
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new CheckLinkResult(r.GetInt32(0), r.GetInt32(1));
    }
}
