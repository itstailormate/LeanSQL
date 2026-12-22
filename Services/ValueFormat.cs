using System.Globalization;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>How LeanSQL changes a database value into text: invariant culture (dots, ISO dates), the same as SSMS.</summary>
public static class ValueFormat
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private const int MaxScale = 7; // the most decimals that a SQL date type has

    // ── The rules: this one location sets the text of each type. The two read methods below use it. ──

    /// <summary>
    /// The pattern of a SQL date type, the same as in SSMS. <paramref name="scale"/> is the number of decimals of datetime2, time
    /// and datetimeoffset. Null for all other types.
    /// </summary>
    internal static string? DatePattern(string sqlType, int scale) => sqlType.ToLowerInvariant() switch
    {
        "date" => "yyyy-MM-dd",
        "smalldatetime" => "yyyy-MM-dd HH:mm:ss",
        "datetime" => "yyyy-MM-dd HH:mm:ss.fff",
        "datetime2" => "yyyy-MM-dd HH:mm:ss" + Decimals(scale),
        "datetimeoffset" => "yyyy-MM-dd HH:mm:ss" + Decimals(scale) + " zzz",
        "time" => @"hh\:mm\:ss" + Decimals(scale), // the pattern of a TimeSpan
        _ => null
    };

    private static string Decimals(int scale) => scale > 0 ? @"\." + new string('f', scale) : "";

    /// <summary>A date without a known SQL type (sql_variant). It gets all the decimals only if three are not sufficient.</summary>
    private static string Text(DateTime dt) =>
        dt.ToString(dt.Ticks % TimeSpan.TicksPerMillisecond == 0 ? "yyyy-MM-dd HH:mm:ss.fff" : "yyyy-MM-dd HH:mm:ss.fffffff", Invariant);
    private static string Text(DateTimeOffset dto) => dto.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", Invariant);
    private static string Text(TimeSpan ts) => ts.ToString("c", Invariant);
    private static string Text(bool b) => b ? "1" : "0";
    private static string Text(Guid g) => g.ToString("D").ToUpperInvariant();
    private static string Number<T>(T n) where T : IFormattable => n.ToString(null, Invariant); // generic: no boxing
    public static string Hex(byte[] bytes) => "0x" + Convert.ToHexString(bytes);

    /// <summary>A value of any type as text.</summary>
    private static string? Text(object v) => v switch
    {
        string s => s, // full length. ResultSet makes shorter only the values that the grid shows.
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

    /// <summary>Column <paramref name="i"/> of the current row as text. Null for SQL NULL. This method never throws an exception.</summary>
    public static string? Of(SqlDataReader reader, int i) => For(reader, i)(reader, i);

    /// <summary>The general read: it gets the value as an object. The .NET type sets the text.</summary>
    private static string? General(SqlDataReader reader, int i)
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
    /// A reader for column <paramref name="i"/>. The app selects it one time for each result set, from the column type. The usual types use
    /// typed getters, which do not box each value.
    /// </summary>
    public static Func<SqlDataReader, int, string?> For(SqlDataReader reader, int i)
    {
        Type? type;
        try { type = reader.GetFieldType(i); }
        catch { return General; }

        if ((DateReader(reader, i) ?? TypedReader(type)) is not { } read) return General;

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

    /// <summary>
    /// The reader of a date column. The .NET type is not sufficient, because date, datetime and datetime2 are all a DateTime.
    /// Null if the column is not a date type.
    /// </summary>
    private static Func<SqlDataReader, int, string>? DateReader(SqlDataReader reader, int i)
    {
        string type;
        try { type = reader.GetDataTypeName(i); }
        catch { return null; }

        if (DatePattern(type, MaxScale) == null) return null;
        var pattern = DatePattern(type, Scale(reader, i))!;
        return type.ToLowerInvariant() switch
        {
            "time" => (r, c) => r.GetTimeSpan(c).ToString(pattern, Invariant),
            "datetimeoffset" => (r, c) => r.GetDateTimeOffset(c).ToString(pattern, Invariant),
            _ => (r, c) => r.GetDateTime(c).ToString(pattern, Invariant)
        };
    }

    /// <summary>The number of decimals of a column. If the server does not tell it, all decimals show.</summary>
    private static int Scale(SqlDataReader reader, int i)
    {
        try { return reader.GetColumnSchema()[i].NumericScale is { } scale and >= 0 and <= MaxScale ? scale : MaxScale; }
        catch { return MaxScale; }
    }

    /// <summary>
    /// The typed getter for the .NET type of a column. Null if there is no typed getter. Then the app uses the general
    /// reader.
    /// The type itself can be null: SqlClient gives no type for geography, geometry and hierarchyid if
    /// Microsoft.SqlServer.Types is not installed (LeanSQL does not include it).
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
        [typeof(Guid)] = (r, c) => Text(r.GetGuid(c)),
    };

    /// <summary>
    /// Use this if the plain read fails. A decimal(38) that is out of the .NET decimal range is read as SqlDecimal.
    /// CLR types (geography, hierarchyid…) that need additional assemblies come out as their raw bytes.
    /// </summary>
    private static string Fallback(SqlDataReader reader, int i)
    {
        try
        {
            if (reader.GetFieldType(i) == typeof(decimal)) return reader.GetSqlDecimal(i).ToString();
        }
        catch { /* the value is not a decimal */ }
        try { return Hex(reader.GetSqlBytes(i).Value); }
        catch { return $"<{reader.GetDataTypeName(i)}>"; }
    }
}
