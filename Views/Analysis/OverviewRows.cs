using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

/// <summary>One row of the tables list of the Overview (the DataGrid binds it, sorts on the numbers, and shows formatted values).</summary>
public sealed class OverviewTableRow
{
    internal OverviewTableRow(TableLine line)
    {
        Line = line;
        Id = line.Table.ObjectId;
        Table = line.Table.FullName;
        Group = line.Group.Length == 0 ? "(none)" : line.Group;
        Rows = line.Table.Rows;
        Columns = line.Columns;
        Width = line.Width;
        WidthText = line.MaxColumns > 0 ? $"{AnalysisUi.Count(line.Width)} + {line.MaxColumns} max" : AnalysisUi.Count(line.Width);
        UsedKb = line.Table.UsedKb;
        UsedText = AnalysisUi.Size(line.Table.UsedKb);
        KbPerRow = line.KbPerRow ?? -1;
        KbPerRowText = line.KbPerRow is { } k ? k.ToString(k < 10 ? "N2" : "N0") : "";
        Key = line.Table.HasKey ? "✓" : "—";
    }

    internal TableLine Line { get; }
    public int Id { get; }
    public string Table { get; }
    public string Group { get; }
    public long Rows { get; }
    public int Columns { get; }
    public int Width { get; }
    public string WidthText { get; }
    public long UsedKb { get; }
    public string UsedText { get; }
    public double KbPerRow { get; }
    public string KbPerRowText { get; }
    public string Key { get; }
}

/// <summary>One row of "Columns of selected".</summary>
public sealed class OverviewColumnRow
{
    internal OverviewColumnRow(AnalysedColumn c)
    {
        Ordinal = c.Ordinal;
        Name = c.Name;
        Type = OverviewStats.TypeText(c);
        Nullable = c.Nullable ? "yes" : "";
        Key = c.InKey ? "key" : "";
    }

    public int Ordinal { get; }
    public string Name { get; }
    public string Type { get; }
    public string Nullable { get; }
    public string Key { get; }
}
