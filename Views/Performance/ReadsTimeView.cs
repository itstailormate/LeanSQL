using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views.Performance;

/// <summary>
/// The Reads &amp; time tab (Detailed runs). It shows the reads for each table from STATISTICS IO. You can sort by any column, and a
/// share-of-reads bar shows. On the right, it shows server CPU / elapsed / compile time from STATISTICS TIME, and the
/// CPU and elapsed time of each statement from its actual plan.
/// </summary>
public sealed class ReadsTimeView : DockPanel
{
    private readonly Grid _tables = new() { Margin = new Thickness(12, 6, 12, 12) };
    private readonly StackPanel _time = new() { Margin = new Thickness(14, 10, 14, 12) };
    private IoStatistics? _io;
    private IReadOnlyList<PlanStatement> _plans = Array.Empty<PlanStatement>();
    private static readonly Func<TableReads, IComparable> ShareOfReads = t => t.AllLogicalReads;
    private Func<TableReads, IComparable> _sortBy = ShareOfReads;
    private bool _descending = true;

    public ReadsTimeView()
    {
        var bar = new DockPanel { Margin = new Thickness(12, 8, 8, 4) };
        var copy = new Button { Content = "Copy", ToolTip = "Copy the table, tab-separated (pastes into Excel)" };
        copy.SetResourceReference(StyleProperty, "SmallButton");
        copy.Click += (_, _) => CopyTable();
        SetDock(copy, Dock.Right);
        bar.Children.Add(copy);
        var note = new TextBlock
        {
            Text = "From SET STATISTICS IO / TIME. Reads are 8 KB pages: logical = from memory or disk, physical + read-ahead = had to come from disk. Click a heading to sort.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        bar.Children.Add(note);
        SetDock(bar, Dock.Top);
        Children.Add(bar);

        var side = new Border { Width = 340, BorderThickness = new Thickness(1, 0, 0, 0), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _time } };
        side.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");
        SetDock(side, Dock.Right);
        Children.Add(side);

        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _tables
        });
    }

    public void Show(IoStatistics io, IReadOnlyList<PlanStatement> plans)
    {
        _io = io;
        _plans = plans;
        DrawTables();
        DrawTime();
    }

    // ───────────────────────────── reads per table ─────────────────────────────

    internal static readonly (string Title, Func<TableReads, IComparable> Key, Func<TableReads, string> Text)[] Columns =
    {
        ("Table", t => t.Table, t => t.Table),
        ("Scans", t => t.Scans, t => PlanFormat.Number(t.Scans)),
        ("Logical reads", t => t.LogicalReads, t => PlanFormat.Number(t.LogicalReads)),
        ("Physical", t => t.PhysicalReads, t => PlanFormat.Number(t.PhysicalReads)),
        ("Read-ahead", t => t.ReadAheadReads, t => PlanFormat.Number(t.ReadAheadReads)),
        ("LOB logical", t => t.LobLogicalReads, t => PlanFormat.Number(t.LobLogicalReads)),
    };

    private void DrawTables()
    {
        _tables.Children.Clear();
        _tables.RowDefinitions.Clear();
        _tables.ColumnDefinitions.Clear();
        if (_io is not { } io) return;
        if (io.Tables.Count == 0)
        {
            _tables.Children.Add(Text("No table reads were reported (the script read no tables).", muted: true));
            return;
        }

        foreach (var _ in Columns) _tables.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tables.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) }); // share of reads

        var rows = _descending ? io.Tables.OrderByDescending(_sortBy).ToList() : io.Tables.OrderBy(_sortBy).ToList();
        var total = Math.Max(1, io.AllLogicalReads);
        var top = io.Tables.Max(t => t.AllLogicalReads);

        _tables.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < Columns.Length; c++) AddHeader(Columns[c].Title, Columns[c].Key, c);
        AddHeader("Share of reads", ShareOfReads, Columns.Length);

        for (var r = 0; r < rows.Count; r++)
        {
            var t = rows[r];
            _tables.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < Columns.Length; c++)
            {
                var cell = Text(Columns[c].Text(t), right: c > 0, mono: c == 0);
                Place(cell, r + 1, c);
            }
            var reads = t.AllLogicalReads;
            var track = new Border { Height = 7, CornerRadius = new CornerRadius(4), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            track.SetResourceReference(Border.BackgroundProperty, "Lean.LineBrush");
            var fill = new Border { Height = 7, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(2, 146.0 * reads / total) };
            fill.SetResourceReference(Border.BackgroundProperty, reads == top && rows.Count > 1 ? "Lean.ErrorBrush" : "Lean.AccentBrush");
            var share = new Grid { Children = { track, fill }, ToolTip = PlanFormat.Pct((double)reads / total) + " of all reads" };
            fill.Margin = new Thickness(14, 0, 0, 0);
            Place(share, r + 1, Columns.Length);
        }
    }

    private void AddHeader(string title, Func<TableReads, IComparable> key, int column)
    {
        var sorted = ReferenceEquals(key, _sortBy);
        var isShare = column == Columns.Length;
        var mark = sorted ? (_descending ? " ▾" : " ▴") : "";
        var header = Text(title + mark, muted: true, bold: true, right: column > 0 && !isShare);
        if (isShare) header.Margin = new Thickness(14, 3, 0, 3); // above the bars
        header.Cursor = Cursors.Hand;
        header.MouseLeftButtonUp += (_, _) =>
        {
            _descending = !sorted || !_descending;
            _sortBy = key;
            DrawTables();
        };
        Place(header, 0, column);
    }

    private void Place(UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        _tables.Children.Add(element);
    }

    // ───────────────────────────── time ─────────────────────────────

    private void DrawTime()
    {
        _time.Children.Clear();
        if (_io is not { } io) return;
        _time.Children.Add(Heading("TIME"));
        Property("Server CPU", PlanFormat.Ms(io.CpuMs));
        Property("Server elapsed", PlanFormat.Ms(io.ElapsedMs));
        if (io.CompileCpuMs > 0 || io.CompileElapsedMs > 0)
            Property("Parse and compile", $"{PlanFormat.Ms(io.CompileCpuMs)} CPU · {PlanFormat.Ms(io.CompileElapsedMs)}");

        var timed = _plans.Where(p => p.CpuMs != null || p.ElapsedMs != null).ToList();
        if (timed.Count > 0)
        {
            _time.Children.Add(Heading("PER STATEMENT", top: 16));
            for (var i = 0; i < timed.Count; i++)
            {
                var p = timed[i];
                Property($"{i + 1} · {FirstLine(p.Text)}", $"{PlanFormat.Ms(p.CpuMs ?? 0)} CPU · {PlanFormat.Ms(p.ElapsedMs ?? 0)}", mono: true, tip: p.Text);
            }
        }

        if (io.Tables.Any(t => t.Table.StartsWith("Work", StringComparison.OrdinalIgnoreCase)))
            _time.Children.Add(Text("Worktable / Workfile are tempdb helpers (sorts, hashes, spools); a large one is worth a look.", muted: true, wrap: true, top: 14));
    }

    private void Property(string name, string value, bool mono = false, string? tip = null)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), ToolTip = tip };
        var label = Text(name, muted: true, mono: mono);
        label.MaxWidth = 170;
        label.Margin = new Thickness(0, 0, 12, 0);
        SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(Text(value, right: true));
        _time.Children.Add(row);
    }

    // ───────────────────────────── helpers ─────────────────────────────

    private static TextBlock Heading(string text, double top = 0)
    {
        var heading = new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 4) };
        heading.SetResourceReference(StyleProperty, "PanelHeading");
        return heading;
    }

    private static TextBlock Text(string text, bool muted = false, bool bold = false, bool right = false, bool mono = false, bool wrap = false, double top = 0)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(right ? 14 : 0, 3 + top, 0, 3),
            TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis
        };
        if (mono) t.SetResourceReference(TextBlock.FontFamilyProperty, "CodeFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "Lean.MutedBrush" : "Lean.TextBrush");
        return t;
    }

    private static string FirstLine(string sql)
    {
        var one = string.Join(" ", sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= 40 ? one : one[..39] + "…";
    }

    private void CopyTable()
    {
        if (_io is not { } io) return;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join("\t", Columns.Select(c => c.Title)));
        foreach (var t in io.Tables)
            sb.AppendLine($"{t.Table}\t{t.Scans}\t{t.LogicalReads}\t{t.PhysicalReads}\t{t.ReadAheadReads}\t{t.LobLogicalReads}");
        ClipboardText.Copy(sb.ToString());
    }
}
