namespace LeanSQL.Views.Editing;

/// <summary>
/// The T-SQL words that the editor knows. Resources/TSQL.xshd highlights them (the same lists). Beautify changes them to upper case,
/// and autocomplete shows them. They come from one list. Thus, the three always agree.
/// </summary>
public static class SqlWords
{
    /// <summary>Reserved keywords, and non-reserved words that look like keywords (ROWS, NEXT, NOLOCK …).</summary>
    public static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADD", "ALL", "ALTER", "AND", "ANSI_NULLS", "ANY", "APPLY", "AS", "ASC", "AUTHORIZATION", "BACKUP", "BEGIN", "BETWEEN",
        "BREAK", "BROWSE", "BULK", "BY", "CASCADE", "CASE", "CATCH", "CHECK", "CHECKPOINT", "CLOSE", "CLUSTERED", "COLUMN",
        "COMMIT", "COMPUTE", "CONCAT_NULL_YIELDS_NULL", "CONSTRAINT", "CONTAINS", "CONTAINSTABLE", "CONTINUE", "CREATE",
        "CROSS", "CURRENT", "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "CURRENT_USER", "CURSOR", "DATABASE", "DBCC",
        "DEALLOCATE", "DECLARE", "DEFAULT", "DELETE", "DENY", "DESC", "DISK", "DISTINCT", "DISTRIBUTED", "DOUBLE", "DROP",
        "DUMP", "ELSE", "END", "ERRLVL", "ESCAPE", "EXCEPT", "EXEC", "EXECUTE", "EXISTS", "EXIT", "EXTERNAL", "FETCH", "FILE",
        "FILLFACTOR", "FIRST", "FOLLOWING", "FOR", "FOREIGN", "FREETEXT", "FREETEXTTABLE", "FROM", "FULL", "FUNCTION", "GO",
        "GOTO", "GRANT", "GROUP", "HASH", "HAVING", "HOLDLOCK", "IDENTITY", "IDENTITYCOL", "IDENTITY_INSERT", "IF", "IN",
        "INCLUDE", "INDEX", "INNER", "INSERT", "INTERSECT", "INTO", "IS", "JOIN", "KEY", "KILL", "LAST", "LEFT", "LIKE",
        "LINENO", "LOAD", "LOOP", "MATCHED", "MAXDOP", "MERGE", "NATIONAL", "NEXT", "NOCHECK", "NOCOUNT", "NOLOCK",
        "NONCLUSTERED", "NOT", "NOWAIT", "NULL", "OF", "OFF", "OFFSET", "OFFSETS", "ON", "ONLY", "OPEN", "OPENDATASOURCE",
        "OPENQUERY", "OPENROWSET", "OPENXML", "OPTION", "OR", "ORDER", "OUTER", "OUTPUT", "OVER", "PARTITION", "PERCENT",
        "PERSISTED", "PIVOT", "PLAN", "PRECEDING", "PRECISION", "PRIMARY", "PRINT", "PROC", "PROCEDURE", "PUBLIC",
        "QUOTED_IDENTIFIER", "RAISERROR", "RANGE", "READ", "READTEXT", "READUNCOMMITTED", "RECOMPILE", "RECONFIGURE",
        "REFERENCES", "REPLICATION", "RESTORE", "RESTRICT", "RETURN", "RETURNS", "REVERT", "REVOKE", "RIGHT", "ROLLBACK",
        "ROW", "ROWCOUNT", "ROWGUIDCOL", "ROWS", "RULE", "SAVE", "SCHEMA", "SELECT", "SEMANTICKEYPHRASETABLE",
        "SEMANTICSIMILARITYDETAILSTABLE", "SEMANTICSIMILARITYTABLE", "SESSION_USER", "SET", "SETUSER", "SHUTDOWN", "SOME",
        "STATISTICS", "SYSTEM_TIME", "SYSTEM_USER", "TABLE", "TABLESAMPLE", "TEXTSIZE", "THEN", "THROW", "TIES", "TO", "TOP",
        "TRAN", "TRANSACTION", "TRIGGER", "TRUNCATE", "TRY", "TSEQUAL", "UNBOUNDED", "UNION", "UNIQUE", "UNPIVOT", "UPDATE",
        "UPDATETEXT", "USE", "USER", "VALUES", "VARYING", "VIEW", "WAITFOR", "WHEN", "WHERE", "WHILE", "WITH", "WITHIN",
        "WRITETEXT", "XACT_ABORT", "ZONE"
    };

    /// <summary>
    /// Words that are keywords only by convention. Beautify changes them to upper case, but not if they are a name
    /// (after AS or before a dot).
    /// </summary>
    public static readonly HashSet<string> Unreserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "ANSI_NULLS", "APPLY", "CATCH", "CONCAT_NULL_YIELDS_NULL", "FIRST", "FOLLOWING", "GO", "HASH", "INCLUDE", "LAST",
        "LOOP", "MATCHED", "MAXDOP", "NEXT", "NOCOUNT", "NOLOCK", "NOWAIT", "OFFSET", "ONLY", "OUTPUT", "PARTITION",
        "PERSISTED", "PRECEDING", "QUOTED_IDENTIFIER", "RANGE", "READUNCOMMITTED", "RECOMPILE", "RETURNS", "ROW", "ROWS",
        "SYSTEM_TIME", "THROW", "TIES", "TRY", "UNBOUNDED", "XACT_ABORT", "ZONE"
    };

    /// <summary>Built-in functions (COLLATE is in this list, so that it looks like a function).</summary>
    public static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ABS", "ACOS", "APPROX_COUNT_DISTINCT", "APPROX_PERCENTILE_CONT", "APPROX_PERCENTILE_DISC", "APP_NAME", "ASCII",
        "ASIN", "ATAN", "ATN2", "AVG", "BINARY_CHECKSUM", "CAST", "CEILING", "CHARINDEX", "CHECKSUM", "CHECKSUM_AGG", "CHOOSE",
        "COALESCE", "COLLATE", "COL_LENGTH", "COL_NAME", "COMPRESS", "CONCAT", "CONCAT_WS", "CONTEXT_INFO", "CONVERT", "COS",
        "COT", "COUNT", "COUNT_BIG", "CUME_DIST", "DATALENGTH", "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATEFROMPARTS",
        "DATENAME", "DATEPART", "DATETIME2FROMPARTS", "DATETIMEFROMPARTS", "DATETIMEOFFSETFROMPARTS", "DATETRUNC",
        "DATE_BUCKET", "DAY", "DB_ID", "DB_NAME", "DECOMPRESS", "DEGREES", "DENSE_RANK", "DIFFERENCE", "EOMONTH", "ERROR_LINE",
        "ERROR_MESSAGE", "ERROR_NUMBER", "ERROR_PROCEDURE", "ERROR_SEVERITY", "ERROR_STATE", "EXP", "FIRST_VALUE", "FLOOR",
        "FORMAT", "FORMATMESSAGE", "GETDATE", "GETUTCDATE", "GREATEST", "GROUPING", "GROUPING_ID", "HASHBYTES", "HOST_NAME",
        "IDENT_CURRENT", "IIF", "ISDATE", "ISJSON", "ISNULL", "ISNUMERIC", "JSON_ARRAY", "JSON_MODIFY", "JSON_OBJECT",
        "JSON_QUERY", "JSON_VALUE", "LAG", "LAST_VALUE", "LEAD", "LEAST", "LEN", "LOG", "LOG10", "LOWER", "LTRIM", "MAX",
        "MIN", "MONTH", "NEWID", "NEWSEQUENTIALID", "NTILE", "NULLIF", "OBJECT_ID", "OBJECT_NAME",
        "OBJECT_SCHEMA_NAME", "OPENJSON", "PARSE", "PATINDEX", "PERCENTILE_CONT", "PERCENTILE_DISC", "PERCENT_RANK", "PI",
        "POWER", "QUOTENAME", "RADIANS", "RAND", "RANK", "REPLACE", "REPLICATE", "REVERSE", "ROUND", "ROWCOUNT_BIG",
        "ROW_NUMBER", "RTRIM", "SCHEMA_ID", "SCHEMA_NAME", "SCOPE_IDENTITY", "SESSION_CONTEXT", "SIGN", "SIN",
        "SMALLDATETIMEFROMPARTS", "SOUNDEX", "SPACE", "SQRT", "SQUARE", "STDEV", "STDEVP", "STR", "STRING_AGG",
        "STRING_ESCAPE", "STRING_SPLIT", "STUFF", "SUBSTRING", "SUM", "SUSER_NAME", "SUSER_SNAME", "SWITCHOFFSET",
        "SYSDATETIME", "SYSDATETIMEOFFSET", "SYSUTCDATETIME", "TAN", "TIMEFROMPARTS", "TODATETIMEOFFSET", "TRANSLATE", "TRIM",
        "TRY_CAST", "TRY_CONVERT", "TRY_PARSE", "TYPE_NAME", "UNICODE", "UPPER", "USER_NAME", "VAR", "VARP", "XACT_STATE",
        "YEAR"
    };

    public static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        "bigint", "binary", "bit", "char", "date", "datetime", "datetime2", "datetimeoffset", "decimal", "float", "geography",
        "geometry", "hierarchyid", "image", "int", "json", "money", "nchar", "ntext", "numeric", "nvarchar", "real",
        "rowversion", "smalldatetime", "smallint", "smallmoney", "sql_variant", "sysname", "text", "time", "timestamp",
        "tinyint", "uniqueidentifier", "varbinary", "varchar", "vector", "xml"
    };
}
