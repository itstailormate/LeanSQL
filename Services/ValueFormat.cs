using System.Globalization;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>How LeanSQL turns a database value into text: invariant culture (dots, ISO dates), like SSMS.</summary>
public static class ValueFormat
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // ── The rules: one place says how each type reads, used by both ways of reading below. ──

    private static string Text(DateTime dt) => dt.ToString("yyyy-MM-dd HH:mm:ss.fff", Invariant);
    private static string Text(DateTimeOffset dto) => dto.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", Invariant);
    private static string Text(TimeSpan ts) => ts.ToString("c", Invariant);
    private static string Text(bool b) => b ? "1" : "0";
    private static string Text(Guid g) => g.ToString("D").ToUpperInvariant();
    private static string Number<T>(T n) where T : IFormattable => n.ToString(null, Invariant); // generic: no boxing
    public static string Hex(byte[] bytes) => "0x" + Convert.ToHexString(bytes);

    /// <summary>A value of any type as text.</summary>
    private static string? Text(object v) => v switch
    {
        string s => s, // full length; ResultSet shortens only what the grid shows
        DateTime dt => Text(dt),
        DateTimeOffset dto => Text(dto),
        TimeSpan ts => Text(ts),
        bool b => Text(b),
        byte[] bytes => Hex(bytes),
        Guid g => Text(g),
        IFormattable f => Number(f),
        _ => v.ToString()
    };

    // ── Reading ──

    /// <summary>Column <paramref name="i"/> of the current row as text; null for SQL NULL. Never throws.</summary>
    public static string? Of(SqlDataReader reader, int i)
    {
        try
        {
            return reader.IsDBNull(i) ? null : Text(reader.GetValue(i));
        }
        catch
        {
            return Fallback(reader, i);
        }
    }

    /// <summary>
    /// A reader for column <paramref name="i"/>, picked once per result set from its type: the common types are
    /// read with typed getters, which skip boxing every value. Same text as <see cref="Of"/> (same rules above).
    /// </summary>
    public static Func<SqlDataReader, int, string?> For(SqlDataReader reader, int i)
    {
        Type? type;
        try { type = reader.GetFieldType(i); }
        catch { return Of; }

        if (TypedReader(type) is not { } read) return Of;

        return (r, c) =>
        {
            try
            {
                return r.IsDBNull(c) ? null : read(r, c);
            }
            catch
            {
                return Fallback(r, c);
            }
        };
    }

    /// <summary>Typed reads for the common column types; anything else goes through <see cref="Of"/>.</summary>
    /// <summary>
    /// The typed getter for a column's .NET type, or null when it has none: then the general reader (<see cref="Of"/>) is
    /// used. The type itself can be null: SqlClient reports no type for geography, geometry and hierarchyid when
    /// Microsoft.SqlServer.Types isn't there (LeanSQL doesn't ship it).
    /// </summary>
    internal static Func<SqlDataReader, int, string>? TypedReader(Type? type) =>
        type != null && Typed.TryGetValue(type, out var read) ? read : null;

    private static readonly Dictionary<Type, Func<SqlDataReader, int, string>> Typed = new()
    {
        [typeof(string)] = (r, c) => r.GetString(c),
        [typeof(int)] = (r, c) => Number(r.GetInt32(c)),
        [typeof(long)] = (r, c) => Number(r.GetInt64(c)),
        [typeof(short)] = (r, c) => Number(r.GetInt16(c)),
        [typeof(byte)] = (r, c) => Number(r.GetByte(c)),
        [typeof(decimal)] = (r, c) => Number(r.GetDecimal(c)),
        [typeof(double)] = (r, c) => Number(r.GetDouble(c)),
        [typeof(float)] = (r, c) => Number(r.GetFloat(c)),
        [typeof(bool)] = (r, c) => Text(r.GetBoolean(c)),
        [typeof(DateTime)] = (r, c) => Text(r.GetDateTime(c)),
        [typeof(Guid)] = (r, c) => Text(r.GetGuid(c)),
    };

    /// <summary>
    /// When the plain read fails: a decimal(38) beyond .NET's decimal range still reads as SqlDecimal;
    /// CLR types (geography, hierarchyid…) that need extra assemblies come out as their raw bytes.
    /// </summary>
    private static string Fallback(SqlDataReader reader, int i)
    {
        try
        {
            if (reader.GetFieldType(i) == typeof(decimal)) return reader.GetSqlDecimal(i).ToString();
        }
        catch { /* not a decimal after all */ }
        try { return Hex(reader.GetSqlBytes(i).Value); }
        catch { return $"<{reader.GetDataTypeName(i)}>"; }
    }
}
