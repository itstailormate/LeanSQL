namespace LeanSQL.Services.Analysis;

public enum GroupBy { Schema, Prefix }

/// <summary>The findings of the Overview. Each finding has a count, and you can click it.</summary>
public enum Finding
{
    /// <summary>No primary key or (non-filtered) unique index.</summary>
    NoKey,
    /// <summary>0 rows.</summary>
    Empty,
    /// <summary>The declared row width is more than <see cref="OverviewStats.WideRowBytes"/>.</summary>
    WideRow,
    /// <summary>Has (max) columns.</summary>
    HasMax,
}

public enum LargestBy { Size, Rows, Width }

public sealed record Tiles(int Schemas, int Prefixes, int Tables, int EmptyTables, int Columns, long Rows, long UsedKb,
    long ReservedKb, int WithoutKey);

/// <summary>One group (schema or app prefix) of the breakdown. <see cref="Share"/> is the part of the used size, 0..1.</summary>
public sealed record GroupLine(string Group, int Tables, long Rows, long UsedKb, double Share);

/// <summary>One row of the tables list (and of Largest tables).</summary>
public sealed record TableLine(AnalysedTable Table, string Group, int Columns, int Width, int MaxColumns, double? KbPerRow);

/// <summary>The filter on the tables list. Each part that is set must match.</summary>
public sealed record OverviewFilter(string? Group, string? DataType, Finding? Finding, string? Text)
{
    public static OverviewFilter None { get; } = new(null, null, null, null);
    public bool IsEmpty => Group == null && DataType == null && Finding == null && string.IsNullOrWhiteSpace(Text);
}

/// <summary>All data that the Overview tab shows, calculated from a picture (after Leave out). Pure.</summary>
public static class OverviewStats
{
    public const int WideRowBytes = 8060;
    public const int LargestCount = 15;

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static string GroupOf(AnalysedTable t, GroupBy by) => by == GroupBy.Schema ? t.Schema : t.Prefix;

    public static Tiles Tiles(DatabasePicture p) => new(
        Schemas: p.Tables.Select(t => t.Schema).Distinct(Names).Count(),
        Prefixes: p.Tables.Select(t => t.Prefix).Distinct(Names).Count(),
        Tables: p.Tables.Count,
        EmptyTables: p.Tables.Count(t => t.Rows == 0),
        Columns: p.Tables.Sum(t => t.Columns.Count),
        Rows: p.Tables.Sum(t => t.Rows),
        UsedKb: p.Tables.Sum(t => t.UsedKb),
        ReservedKb: p.Tables.Sum(t => t.ReservedKb),
        WithoutKey: p.Tables.Count(t => !t.HasKey));

    public static IReadOnlyList<GroupLine> Breakdown(DatabasePicture p, GroupBy by)
    {
        var total = p.Tables.Sum(t => t.UsedKb);
        return p.Tables
            .GroupBy(t => GroupOf(t, by), Names)
            .Select(g =>
            {
                var used = g.Sum(t => t.UsedKb);
                return new GroupLine(g.Key, g.Count(), g.Sum(t => t.Rows), used, total > 0 ? (double)used / total : 0);
            })
            .OrderByDescending(g => g.UsedKb).ThenBy(g => g.Group, Names)
            .ToList();
    }

    public static IReadOnlyList<(string Type, int Count)> ColumnTypes(DatabasePicture p) =>
        p.Tables.SelectMany(t => t.Columns)
            .GroupBy(c => c.DataType, Names)
            .Select(g => (Type: g.Key, Count: g.Count()))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Type, Names)
            .ToList();

    public static IReadOnlyDictionary<Finding, int> Findings(DatabasePicture p) =>
        Enum.GetValues<Finding>().ToDictionary(f => f, f => p.Tables.Count(t => Has(t, f)));

    public static bool Has(AnalysedTable t, Finding f) => f switch
    {
        Finding.NoKey => !t.HasKey,
        Finding.Empty => t.Rows == 0,
        Finding.WideRow => t.DeclaredWidth > WideRowBytes,
        Finding.HasMax => t.MaxColumns > 0,
        _ => false,
    };

    public static IReadOnlyList<TableLine> Largest(DatabasePicture p, LargestBy by, GroupBy group)
    {
        Func<AnalysedTable, long> key = by switch
        {
            LargestBy.Rows => t => t.Rows,
            LargestBy.Width => t => t.DeclaredWidth,
            _ => t => t.UsedKb,
        };
        return p.Tables
            .OrderByDescending(key).ThenBy(t => t.Name, Names).ThenBy(t => t.Schema, Names)
            .Take(LargestCount)
            .Select(t => Line(t, group))
            .ToList();
    }

    /// <summary>The tables list, in the sequence of the picture (schema, name). The view sorts it.</summary>
    public static IReadOnlyList<TableLine> Tables(DatabasePicture p, GroupBy by, OverviewFilter f)
    {
        var text = string.IsNullOrWhiteSpace(f.Text) ? null : f.Text.Trim();
        return p.Tables
            .Where(t => f.Group == null || Names.Equals(GroupOf(t, by), f.Group))
            .Where(t => f.DataType == null || t.Columns.Any(c => Names.Equals(c.DataType, f.DataType)))
            .Where(t => f.Finding is not { } finding || Has(t, finding))
            .Where(t => text == null || Matches(t, text))
            .Select(t => Line(t, by))
            .ToList();
    }

    /// <summary>The filter box: a table name, or a table with a column of that name (a part of the name, in upper or lower case).</summary>
    public static bool Matches(AnalysedTable t, string text) =>
        t.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        t.FullName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        t.Columns.Any(c => c.Name.Contains(text, StringComparison.OrdinalIgnoreCase));

    public static TableLine Line(AnalysedTable t, GroupBy by) =>
        new(t, GroupOf(t, by), t.Columns.Count, t.DeclaredWidth, t.MaxColumns, t.Rows == 0 ? null : (double)t.UsedKb / t.Rows);

    private static readonly HashSet<string> ByteLength = new(StringComparer.OrdinalIgnoreCase) { "varchar", "char", "varbinary", "binary" };
    private static readonly HashSet<string> CharLength = new(StringComparer.OrdinalIgnoreCase) { "nvarchar", "nchar" };

    /// <summary>
    /// The declared type: varchar(50), nvarchar(max), int. max_length is in bytes, thus nvarchar shows half of the
    /// value.
    /// </summary>
    public static string TypeText(AnalysedColumn c) =>
        c.IsMax && (ByteLength.Contains(c.DataType) || CharLength.Contains(c.DataType)) ? $"{c.DataType}(max)"
        : ByteLength.Contains(c.DataType) ? $"{c.DataType}({c.MaxLength})"
        : CharLength.Contains(c.DataType) ? $"{c.DataType}({c.MaxLength / 2})"
        : c.DataType;
}
