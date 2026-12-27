namespace LeanSQL.Builder;

public enum FormatKind { Convert, TryConvert, Cast, TryCast, Coalesce, Time, Collate }

/// <summary>
/// Time steps. The plain units give numbers (DATEPART). SO… gives the first date of the period,
/// and EO… gives the last date. Weeks are ISO weeks (Monday to Sunday). The DATEFIRST setting of the server has no effect.
/// </summary>
public enum TimeUnit
{
    Second, Minute, Hour, Day, Week, Month, Quarter, Year,
    SoDay, SoWeek, SoMonth, SoQuarter, SoYear,
    EoDay, EoWeek, EoMonth, EoQuarter, EoYear
}

/// <summary>One formatting step of an output column. Each step wraps the step before it. The first step wraps the value.</summary>
public sealed class FormatStep
{
    public FormatKind Kind { get; set; }

    /// <summary>The target type for CONVERT or CAST, for example nvarchar(50), date, decimal(18,2).</summary>
    public string Type { get; set; } = "nvarchar(50)";

    /// <summary>The CONVERT style number (for example, 23 for yyyy-mm-dd). Empty if there is no style.</summary>
    public string Style { get; set; } = "";

    /// <summary>
    /// COALESCE fallbacks. Type a comma list, the same as for CASE values. The app puts text in quotes. Numbers and
    /// NULL do not change. Use =expr for SQL.
    /// </summary>
    public string Fallbacks { get; set; } = "";

    public TimeUnit Unit { get; set; } = TimeUnit.Year;

    public string Collation { get; set; } = "Latin1_General_CI_AS";

    public FormatStep Clone() => (FormatStep)MemberwiseClone();
}

/// <summary>The SQL of the formatting steps, and the text that the UI shows for them. This class has no side effects.</summary>
public static class Formatting
{
    /// <summary>Wraps <paramref name="value"/> in each step, from the first step to the last step.</summary>
    public static string Apply(IEnumerable<FormatStep> steps, string value, IReadOnlySet<string>? variables = null) =>
        steps.Aggregate(value, (inner, step) => Wrap(step, inner, variables));

    public static string Wrap(FormatStep step, string x, IReadOnlySet<string>? variables = null)
    {
        var style = step.Style.Trim();
        return step.Kind switch
        {
            FormatKind.Convert => style.Length > 0 ? $"CONVERT({step.Type.Trim()}, {x}, {style})" : $"CONVERT({step.Type.Trim()}, {x})",
            FormatKind.TryConvert => style.Length > 0 ? $"TRY_CONVERT({step.Type.Trim()}, {x}, {style})" : $"TRY_CONVERT({step.Type.Trim()}, {x})",
            FormatKind.Cast => $"CAST({x} AS {step.Type.Trim()})",
            FormatKind.TryCast => $"TRY_CAST({x} AS {step.Type.Trim()})",
            FormatKind.Coalesce => $"COALESCE({string.Join(", ", new[] { x }.Concat(FallbackValues(step.Fallbacks, variables)))})",
            FormatKind.Collate => $"{x} COLLATE {step.Collation.Trim()}",
            _ => Time(step.Unit, x)
        };
    }

    private static IEnumerable<string> FallbackValues(string list, IReadOnlySet<string>? variables)
    {
        var values = TypedValue.SplitList(list).Select(value => TypedValue.ForResult(value, variables)).ToList();
        return values.Count > 0 ? values : new[] { "NULL" };
    }

    /// <summary>The SQL of a time step. Day 0 (1900-01-01) is a Monday. ISO weeks use this day as their start point.</summary>
    public static string Time(TimeUnit unit, string x) => unit switch
    {
        TimeUnit.Second => $"DATEPART(SECOND, {x})",
        TimeUnit.Minute => $"DATEPART(MINUTE, {x})",
        TimeUnit.Hour => $"DATEPART(HOUR, {x})",
        TimeUnit.Day => $"DATEPART(DAY, {x})",
        TimeUnit.Week => $"DATEPART(ISO_WEEK, {x})",
        TimeUnit.Month => $"DATEPART(MONTH, {x})",
        TimeUnit.Quarter => $"DATEPART(QUARTER, {x})",
        TimeUnit.Year => $"DATEPART(YEAR, {x})",
        TimeUnit.SoDay or TimeUnit.EoDay => $"CAST({x} AS date)",
        TimeUnit.SoWeek => $"DATEADD(DAY, -(DATEDIFF(DAY, 0, {x}) % 7), CAST({x} AS date))",
        TimeUnit.EoWeek => $"DATEADD(DAY, 6 - DATEDIFF(DAY, 0, {x}) % 7, CAST({x} AS date))",
        TimeUnit.SoMonth => $"DATEFROMPARTS(YEAR({x}), MONTH({x}), 1)",
        TimeUnit.EoMonth => $"EOMONTH({x})",
        TimeUnit.SoQuarter => $"DATEFROMPARTS(YEAR({x}), DATEPART(QUARTER, {x}) * 3 - 2, 1)",
        TimeUnit.EoQuarter => $"EOMONTH(DATEFROMPARTS(YEAR({x}), DATEPART(QUARTER, {x}) * 3, 1))",
        TimeUnit.SoYear => $"DATEFROMPARTS(YEAR({x}), 1, 1)",
        _ => $"DATEFROMPARTS(YEAR({x}), 12, 31)"
    };

    /// <summary>
    /// The type of a column after its steps. A block that reads the column uses this type to put values in quotes
    /// correctly.
    /// </summary>
    public static string ResultType(IEnumerable<FormatStep> steps, string type) =>
        steps.Aggregate(type, (current, step) => step.Kind switch
        {
            FormatKind.Convert or FormatKind.TryConvert or FormatKind.Cast or FormatKind.TryCast => step.Type.Trim(),
            FormatKind.Time => step.Unit <= TimeUnit.Year ? "int" : "date",
            _ => current
        });

    /// <summary>A step in a small number of characters, for example "YEAR", "SOMONTH", "CONVERT nvarchar(4)".</summary>
    public static string Summary(FormatStep step) => step.Kind switch
    {
        FormatKind.Convert => $"CONVERT {step.Type}" + (step.Style.Trim().Length > 0 ? $" ·{step.Style.Trim()}" : ""),
        FormatKind.TryConvert => $"TRY_CONVERT {step.Type}" + (step.Style.Trim().Length > 0 ? $" ·{step.Style.Trim()}" : ""),
        FormatKind.Cast => $"CAST {step.Type}",
        FormatKind.TryCast => $"TRY_CAST {step.Type}",
        FormatKind.Coalesce => $"COALESCE {step.Fallbacks}".TrimEnd(),
        FormatKind.Collate => $"COLLATE {step.Collation}",
        _ => UnitName(step.Unit)
    };

    private static string UnitName(TimeUnit unit) => unit.ToString().ToUpperInvariant();

    /// <summary>The time steps that the dropdown shows.</summary>
    public static IReadOnlyList<(TimeUnit Unit, string Text)> Units { get; } = new (TimeUnit, string)[]
    {
        (TimeUnit.Second, "SECOND · number"), (TimeUnit.Minute, "MINUTE · number"), (TimeUnit.Hour, "HOUR · number"),
        (TimeUnit.Day, "DAY · number"), (TimeUnit.Week, "WEEK · ISO week number"), (TimeUnit.Month, "MONTH · number"),
        (TimeUnit.Quarter, "QUARTER · number"), (TimeUnit.Year, "YEAR · number"),
        (TimeUnit.SoDay, "SODAY · the date"), (TimeUnit.SoWeek, "SOWEEK · Monday"), (TimeUnit.SoMonth, "SOMONTH · first day"),
        (TimeUnit.SoQuarter, "SOQUARTER · first day"), (TimeUnit.SoYear, "SOYEAR · 1 January"),
        (TimeUnit.EoDay, "EODAY · the date"), (TimeUnit.EoWeek, "EOWEEK · Sunday"), (TimeUnit.EoMonth, "EOMONTH · last day"),
        (TimeUnit.EoQuarter, "EOQUARTER · last day"), (TimeUnit.EoYear, "EOYEAR · 31 December")
    };

    /// <summary>Usual target types for CONVERT and CAST. You can type a different type.</summary>
    public static IReadOnlyList<string> Types { get; } = new[]
    {
        "nvarchar(50)", "nvarchar(max)", "varchar(50)", "nchar(10)", "int", "bigint", "smallint", "tinyint", "bit",
        "decimal(18,2)", "numeric(18,4)", "float", "money", "date", "datetime", "datetime2", "time", "uniqueidentifier"
    };

    /// <summary>CONVERT styles for dates and numbers.</summary>
    public static IReadOnlyList<(string Value, string Text)> Styles { get; } = new[]
    {
        ("", "no style"), ("23", "23 · yyyy-mm-dd"), ("112", "112 · yyyymmdd"), ("120", "120 · yyyy-mm-dd hh:mi:ss"),
        ("121", "121 · yyyy-mm-dd hh:mi:ss.mmm"), ("126", "126 · ISO 8601"), ("103", "103 · dd/mm/yyyy"),
        ("104", "104 · dd.mm.yyyy"), ("105", "105 · dd-mm-yyyy"), ("101", "101 · mm/dd/yyyy"), ("108", "108 · hh:mi:ss"),
        ("1", "1 · money with commas")
    };

    /// <summary>Usual collations. The dropdown also shows the full list from the server.</summary>
    public static IReadOnlyList<string> Collations { get; } = new[]
    {
        "Latin1_General_CI_AS", "Latin1_General_CS_AS", "Latin1_General_BIN2", "SQL_Latin1_General_CP1_CI_AS",
        "SQL_Latin1_General_CP1_CS_AS", "Latin1_General_100_CI_AS_SC_UTF8", "Danish_Norwegian_CI_AS", "Hungarian_CI_AS",
        "German_PhoneBook_CI_AS", "Finnish_Swedish_CI_AS"
    };
}
