namespace LeanSQL.Views.Editing;

/// <summary>A built-in function: its parameters (optional ones in [brackets], "…" for more of the same) and what it does.</summary>
public sealed record FunctionInfo(string Name, IReadOnlyList<string> Parameters, string Description)
{
    /// <summary>"DATEADD(datepart, number, date)".</summary>
    public string Signature => $"{Name}({string.Join(", ", Parameters)})";

    /// <summary>Which parameter argument <paramref name="index"/> fills: past the end, a trailing "…" keeps repeating.</summary>
    public int ParameterAt(int index) =>
        Parameters.Count == 0 ? -1
        : index < Parameters.Count ? index
        : Parameters[^1].Contains('…') ? Parameters.Count - 1 : -1;
}

/// <summary>Signatures and one-line descriptions of the T-SQL built-in functions, for autocomplete and parameter hints.</summary>
public static class FunctionCatalog
{
    public static FunctionInfo? Find(string name) => All.GetValueOrDefault(name);

    /// <summary>Every function in <see cref="SqlWords.Functions"/> has an entry; the test suite checks it.</summary>
    public static IReadOnlyDictionary<string, FunctionInfo> All { get; } = Parse(
        // ── aggregates ──
        "AVG([DISTINCT] expression)|Average of the values (NULLs ignored).",
        "COUNT(* or [DISTINCT] expression)|Number of rows, or of non-NULL values. Returns int.",
        "COUNT_BIG(* or [DISTINCT] expression)|Like COUNT, returning bigint.",
        "SUM([DISTINCT] expression)|Sum of the values (NULLs ignored).",
        "MIN(expression)|Smallest value.",
        "MAX(expression)|Largest value.",
        "STDEV(expression)|Sample standard deviation.",
        "STDEVP(expression)|Population standard deviation.",
        "VAR(expression)|Sample variance.",
        "VARP(expression)|Population variance.",
        "STRING_AGG(expression, separator)|Joins the values into one string. Add WITHIN GROUP (ORDER BY …) for an order.",
        "CHECKSUM_AGG([DISTINCT] expression)|Checksum of the values in a group.",
        "APPROX_COUNT_DISTINCT(expression)|Approximate number of distinct non-NULL values; fast on big tables.",
        "APPROX_PERCENTILE_CONT(percentile)|Approximate interpolated percentile. WITHIN GROUP (ORDER BY …) follows.",
        "APPROX_PERCENTILE_DISC(percentile)|Approximate percentile from the values. WITHIN GROUP (ORDER BY …) follows.",
        "GROUPING(column)|1 when the column is aggregated in a ROLLUP / CUBE row, else 0.",
        "GROUPING_ID(column, …)|Bit mask of GROUPING for several columns.",
        // ── window ──
        "ROW_NUMBER()|Sequential number of the row in its partition. OVER (ORDER BY …) follows.",
        "RANK()|Rank in the partition, with gaps after ties. OVER (ORDER BY …) follows.",
        "DENSE_RANK()|Rank in the partition, without gaps. OVER (ORDER BY …) follows.",
        "NTILE(groups)|Number of the group the row falls in, out of the given count. OVER (ORDER BY …) follows.",
        "LAG(expression, [offset], [default])|Value from a row before this one (1 by default). OVER (ORDER BY …) follows.",
        "LEAD(expression, [offset], [default])|Value from a row after this one (1 by default). OVER (ORDER BY …) follows.",
        "FIRST_VALUE(expression)|First value in the window frame. OVER (ORDER BY …) follows.",
        "LAST_VALUE(expression)|Last value in the window frame. OVER (ORDER BY …) follows.",
        "CUME_DIST()|Cumulative distribution of the row in its partition (0–1).",
        "PERCENT_RANK()|Relative rank of the row in its partition (0–1).",
        "PERCENTILE_CONT(percentile)|Interpolated percentile. WITHIN GROUP (ORDER BY …) OVER (…) follows.",
        "PERCENTILE_DISC(percentile)|Percentile from the values. WITHIN GROUP (ORDER BY …) OVER (…) follows.",
        // ── conversion and NULLs ──
        "CAST(expression AS data_type)|Converts to the type; an error when it can't.",
        "TRY_CAST(expression AS data_type)|Converts to the type; NULL when it can't.",
        "CONVERT(data_type, expression, [style])|Converts to the type; style sets how dates and numbers are written as text (e.g. 23 = yyyy-mm-dd).",
        "TRY_CONVERT(data_type, expression, [style])|Like CONVERT, but NULL when it can't convert.",
        "PARSE(string AS data_type [USING culture])|Text to a date or number, culture aware (slow).",
        "TRY_PARSE(string AS data_type [USING culture])|Like PARSE, but NULL when it can't.",
        "COALESCE(value, value, …)|First value that isn't NULL.",
        "ISNULL(check_expression, replacement)|The replacement when the first value is NULL; typed as the first value.",
        "NULLIF(expression, expression)|NULL when the two are equal, else the first.",
        "IIF(condition, true_value, false_value)|Short CASE WHEN condition THEN … ELSE … END.",
        "CHOOSE(index, value, value, …)|The value at the (1-based) index.",
        "GREATEST(value, value, …)|Largest of the values (SQL Server 2022+).",
        "LEAST(value, value, …)|Smallest of the values (SQL Server 2022+).",
        "ISNUMERIC(expression)|1 when the value converts to some number type. TRY_CAST is stricter.",
        "ISDATE(expression)|1 when the value is a valid date, time or datetime.",
        // ── strings ──
        "LEN(string)|Number of characters, trailing spaces not counted.",
        "DATALENGTH(expression)|Number of bytes.",
        "LEFT(string, count)|The first characters.",
        "RIGHT(string, count)|The last characters.",
        "SUBSTRING(expression, start, length)|Part of a string (start is 1-based).",
        "CHARINDEX(find, string, [start])|Position of the first match, 0 when none.",
        "PATINDEX('%pattern%', string)|Position of the first LIKE-pattern match, 0 when none.",
        "REPLACE(string, find, replacement)|Replaces every match.",
        "TRANSLATE(string, characters, translations)|Replaces characters one for one.",
        "STUFF(string, start, length, insert)|Deletes a part and inserts another string there.",
        "REPLICATE(string, count)|The string repeated.",
        "REVERSE(string)|The characters in reverse order.",
        "SPACE(count)|A string of spaces.",
        "UPPER(string)|Upper case.",
        "LOWER(string)|Lower case.",
        "TRIM([characters FROM] string)|Removes spaces (or the characters) at both ends.",
        "LTRIM(string, [characters])|Removes leading spaces (or characters, 2022+).",
        "RTRIM(string, [characters])|Removes trailing spaces (or characters, 2022+).",
        "CONCAT(value, value, …)|Joins values as text; NULLs count as empty.",
        "CONCAT_WS(separator, value, value, …)|Joins values with a separator, skipping NULLs.",
        "FORMAT(value, format, [culture])|Value as text with a .NET format, e.g. 'yyyy-MM-dd' or 'N2' (slow on many rows).",
        "STR(number, [length], [decimals])|Number as right-aligned text.",
        "QUOTENAME(string, [quote_character])|Adds [brackets] (or the quote) so the name is safe in SQL.",
        "STRING_SPLIT(string, separator, [enable_ordinal])|Table of the parts (column value, and ordinal when enabled).",
        "STRING_ESCAPE(string, 'json')|Escapes the string for JSON.",
        "ASCII(string)|Code of the first character.",
        "UNICODE(string)|Unicode code point of the first character.",
        "SOUNDEX(string)|Four-character code for how the string sounds.",
        "DIFFERENCE(string, string)|How alike two SOUNDEX codes are (0–4).",
        "FORMATMESSAGE(message, [argument], …)|Builds a message from a format string, like printf.",
        "COMPRESS(expression)|GZIP-compressed varbinary.",
        "DECOMPRESS(expression)|Unpacks COMPRESS output (cast it back to text).",
        "HASHBYTES(algorithm, input)|Hash of the input, e.g. 'SHA2_256'.",
        "CHECKSUM(* or expression, …)|Hash value of the row or values.",
        "BINARY_CHECKSUM(* or expression, …)|Case-sensitive checksum.",
        // ── dates ──
        "GETDATE()|Current date and time of the server (datetime).",
        "GETUTCDATE()|Current UTC date and time (datetime).",
        "SYSDATETIME()|Current date and time, more precise (datetime2).",
        "SYSUTCDATETIME()|Current UTC date and time (datetime2).",
        "SYSDATETIMEOFFSET()|Current date, time and time-zone offset.",
        "DATEADD(datepart, number, date)|The date moved by number dateparts, e.g. DATEADD(DAY, -7, GETDATE()).",
        "DATEDIFF(datepart, startdate, enddate)|Datepart boundaries crossed between the dates (int).",
        "DATEDIFF_BIG(datepart, startdate, enddate)|Like DATEDIFF, returning bigint.",
        "DATEPART(datepart, date)|A part of the date as a number, e.g. DATEPART(ISO_WEEK, d).",
        "DATENAME(datepart, date)|A part of the date as text, e.g. the month's name.",
        "DATETRUNC(datepart, date)|The date cut back to the start of the datepart (2022+).",
        "DATE_BUCKET(datepart, number, date, [origin])|Start of the fixed-width bucket the date falls in (2022+).",
        "YEAR(date)|The year as a number.",
        "MONTH(date)|The month as a number (1–12).",
        "DAY(date)|The day of the month as a number.",
        "EOMONTH(start_date, [month_to_add])|Last day of the month.",
        "DATEFROMPARTS(year, month, day)|A date from its parts.",
        "DATETIMEFROMPARTS(year, month, day, hour, minute, seconds, milliseconds)|A datetime from its parts.",
        "DATETIME2FROMPARTS(year, month, day, hour, minute, seconds, fractions, precision)|A datetime2 from its parts.",
        "SMALLDATETIMEFROMPARTS(year, month, day, hour, minute)|A smalldatetime from its parts.",
        "DATETIMEOFFSETFROMPARTS(year, month, day, hour, minute, seconds, fractions, hour_offset, minute_offset, precision)|A datetimeoffset from its parts.",
        "TIMEFROMPARTS(hour, minute, seconds, fractions, precision)|A time from its parts.",
        "SWITCHOFFSET(datetimeoffset, time_zone)|The same moment in another offset.",
        "TODATETIMEOFFSET(expression, time_zone)|Adds an offset to a datetime2.",
        // ── math ──
        "ABS(number)|Absolute value.",
        "CEILING(number)|Smallest whole number not below it.",
        "FLOOR(number)|Largest whole number not above it.",
        "ROUND(number, length, [function])|Rounded to length decimals; function ≠ 0 truncates.",
        "POWER(number, power)|The number raised to the power.",
        "SQRT(number)|Square root.",
        "SQUARE(number)|The number squared.",
        "EXP(number)|e to the power.",
        "LOG(number, [base])|Natural logarithm (or in the base).",
        "LOG10(number)|Base-10 logarithm.",
        "SIGN(number)|-1, 0 or 1.",
        "PI()|π.",
        "RAND([seed])|A random float from 0 to 1 (one value per query; use NEWID for per row).",
        "DEGREES(radians)|Radians to degrees.",
        "RADIANS(degrees)|Degrees to radians.",
        "SIN(radians)|Sine.", "COS(radians)|Cosine.", "TAN(radians)|Tangent.", "COT(radians)|Cotangent.",
        "ASIN(number)|Arcsine.", "ACOS(number)|Arccosine.", "ATAN(number)|Arctangent.", "ATN2(y, x)|Angle of the point (x, y).",
        // ── JSON ──
        "JSON_VALUE(expression, path)|A scalar from JSON, e.g. JSON_VALUE(doc, '$.name').",
        "JSON_QUERY(expression, [path])|An object or array from JSON.",
        "JSON_MODIFY(expression, path, new_value)|The JSON with the value at the path changed.",
        "ISJSON(expression, [type])|1 when the text is valid JSON.",
        "JSON_OBJECT(key: value, …)|A JSON object from key: value pairs (2022+).",
        "JSON_ARRAY(value, …)|A JSON array (2022+).",
        "OPENJSON(expression, [path])|Table of the JSON's items. Add WITH (…) for typed columns.",
        // ── system and metadata ──
        "NEWID()|A new random uniqueidentifier.",
        "NEWSEQUENTIALID()|A new increasing uniqueidentifier (only as a column DEFAULT).",
        "SCOPE_IDENTITY()|The last identity value inserted in this scope.",
        "IDENT_CURRENT(table_name)|The last identity value of the table, from any session.",
        "ROWCOUNT_BIG()|Rows affected by the last statement (bigint).",
        "OBJECT_ID(object_name, [object_type])|The object's id, NULL when it doesn't exist.",
        "OBJECT_NAME(object_id, [database_id])|The object's name.",
        "OBJECT_SCHEMA_NAME(object_id, [database_id])|The schema of the object.",
        "SCHEMA_ID([schema_name])|The schema's id.",
        "SCHEMA_NAME([schema_id])|The schema's name.",
        "DB_ID([database_name])|The database's id.",
        "DB_NAME([database_id])|The database's name (the current one without an id).",
        "COL_NAME(table_id, column_id)|The column's name.",
        "COL_LENGTH(table, column)|The column's length in bytes.",
        "TYPE_NAME(type_id)|The type's name.",
        "SUSER_NAME([server_user_id])|The login name.",
        "SUSER_SNAME([server_user_sid])|The login name from a SID.",
        "USER_NAME([user_id])|The database user name.",
        "APP_NAME()|The application name of the session.",
        "HOST_NAME()|The client computer's name.",
        "SESSION_CONTEXT(key)|A value set with sp_set_session_context.",
        "CONTEXT_INFO()|The session's context_info.",
        "XACT_STATE()|1 in a committable transaction, -1 in one that must roll back, 0 outside.",
        "ERROR_NUMBER()|Error number, in a CATCH block.",
        "ERROR_MESSAGE()|Error text, in a CATCH block.",
        "ERROR_LINE()|Line of the error, in a CATCH block.",
        "ERROR_PROCEDURE()|Procedure of the error, in a CATCH block.",
        "ERROR_SEVERITY()|Severity of the error, in a CATCH block.",
        "ERROR_STATE()|State of the error, in a CATCH block.",
        "COLLATE(collation_name)|Not a function: write value COLLATE name to compare or sort with a collation."
    );

    private static Dictionary<string, FunctionInfo> Parse(params string[] lines)
    {
        var all = new Dictionary<string, FunctionInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var bar = line.IndexOf('|');
            var signature = line[..bar];
            var open = signature.IndexOf('(');
            var name = signature[..open];
            var inside = signature[(open + 1)..^1];
            var parameters = inside.Length == 0 ? Array.Empty<string>() : SplitTopLevel(inside);
            all[name] = new FunctionInfo(name, parameters, line[(bar + 1)..]);
        }
        return all;
    }

    /// <summary>Splits on the commas outside brackets and quotes.</summary>
    private static string[] SplitTopLevel(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\'') quoted = !quoted;
            else if (!quoted && c is '(' or '[') depth++;
            else if (!quoted && c is ')' or ']') depth--;
            else if (!quoted && depth == 0 && c == ',')
            {
                parts.Add(text[start..i].Trim());
                start = i + 1;
            }
        }
        parts.Add(text[start..].Trim());
        return parts.ToArray();
    }
}
