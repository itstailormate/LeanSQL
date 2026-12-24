using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LeanSQL.Services;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views.Performance;

/// <summary>
/// The Client statistics tab: the app-wide <see cref="RunBoard"/>, grouped by query (the query of this tab first, with a highlight).
/// It shows the runs of each query from oldest to newest with ⚡ Analyzer / ⚡ Detailed pills, "SQL changed" marks, ▲ / ▼ against the
/// previous run of the query, an average for each query, and server rows (CPU, elapsed, logical reads) for Detailed runs.
/// While it is on the screen, it draws again when the board changes or when Settings are saved.
/// </summary>
public sealed class ClientStatsView : DockPanel, IDisposable
{
    private readonly int _queryId;
    private readonly Grid _table = new() { Margin = new Thickness(12, 8, 12, 12) };
    private readonly StackPanel _legend = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0) };
    private Subscriptions? _events;

    public ClientStatsView(int queryId)
    {
        _queryId = queryId;

        var bar = new DockPanel { Margin = new Thickness(12, 8, 8, 0) };
        var reset = new Button { Content = "Reset", ToolTip = "Clear the board (every tab's runs)" };
        reset.SetResourceReference(StyleProperty, "SmallButton");
        reset.Click += (_, _) => RunBoard.Reset();
        SetDock(reset, Dock.Right);
        bar.Children.Add(reset);
        // A key for the pills, only if the two types are on the board (with one type, the pills give all the information).
        var key = new TextBlock { Text = "Execute ▾ entries:", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        key.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        _legend.Children.Add(key);
        _legend.Children.Add(Pill(RunMode.Analyzer));
        _legend.Children.Add(Pill(RunMode.Detailed));
        SetDock(_legend, Dock.Right);
        bar.Children.Add(_legend);
        var note = new TextBlock
        {
            Text = "Performance Analyzer runs from every tab, grouped by query (oldest → newest). Arrows compare a run with the same query's previous run. Right-click a run to remove it or copy its SQL.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        bar.Children.Add(note);
        SetDock(bar, Dock.Top);
        Children.Add(bar);

        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _table
        });

        // Draw again each time that it shows (the board can change while it is hidden: a new run is added immediately
        // before this tab shows again), and on changes while it is on the screen.
        Loaded += (_, _) =>
        {
            _events?.Dispose();
            _events = new Subscriptions().OnRunBoardChanged((_, _) => Changed()).OnSettingsSaved((_, _) => Changed());
            Draw();
        };
        Unloaded += (_, _) => _events?.Dispose();
    }

    public void Dispose() => _events?.Dispose();

    private void Changed()
    {
        if (IsLoaded) Dispatcher.InvokeAsync(Draw);
    }

    // ───────────────────────────── the table ─────────────────────────────

    private sealed record Metric(string Name, Func<BoardRun, double?> Value, Func<double, string> Text, double MinChange, bool Server = false, string? Tip = null);

    private static readonly (string Group, Metric[] Metrics)[] Rows =
    {
        ("QUERY", new Metric[]
        {
            new("Rows returned", r => r.Stats.RowsReturned, PlanFormat.Number, double.MaxValue),
            new("Result sets", r => r.Stats.ResultSets, PlanFormat.Number, double.MaxValue),
        }),
        ("NETWORK", new Metric[]
        {
            new("Server round trips", r => r.Stats.RoundTrips, PlanFormat.Number, double.MaxValue),
            new("Bytes received", r => r.Stats.BytesReceived, PlanFormat.Bytes, double.MaxValue),
            new("Packets received", r => r.Stats.PacketsReceived, PlanFormat.Number, double.MaxValue),
        }),
        ("TIME", new Metric[]
        {
            new("Total", r => r.Stats.Total.TotalMilliseconds, Ms, 50),
            new("Waiting on the server", r => r.Stats.ServerWait.TotalMilliseconds, Ms, 50,
                Tip: "Time until each result set started arriving. If the server keeps working while rows stream in, that part counts under Receiving and showing rows; Server elapsed (Detailed runs) is the exact figure."),
            new("Receiving and showing rows", r => r.Stats.Client.TotalMilliseconds, Ms, 50,
                Tip: "Total minus waiting on the server: rows coming over the network and into the grids."),
        }),
        ("SERVER · DETAILED RUNS ONLY", new Metric[]
        {
            new("Server CPU", r => r.Io?.CpuMs, Ms, 50, Server: true),
            new("Server elapsed", r => r.Io?.ElapsedMs, Ms, 50, Server: true),
            new("Compile time", r => r.Io?.CompileElapsedMs, Ms, 50, Server: true,
                Tip: "Parsing and compiling (STATISTICS TIME). High after an edit and low on the next run means the plan was compiled, then cached."),
            new("Logical reads (total)", r => r.LogicalReads, PlanFormat.Number, 100, Server: true),
        }),
    };

    private void Draw()
    {
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        _table.ColumnDefinitions.Clear();

        var groups = RunBoard.Groups(_queryId);
        if (groups.Count == 0)
        {
            _table.Children.Add(Cell("No Performance Analyzer runs yet. Use Execute ▾ › Execute with Performance Analyzer (Ctrl+F5).", muted: true, right: false));
            return;
        }
        var across = App.Settings.CompareAcrossSqlChanges;
        var runs = groups.SelectMany(g => g.Runs).ToList();
        _legend.Visibility = runs.Any(r => r.IsDetailed) && runs.Any(r => !r.IsDetailed) ? Visibility.Visible : Visibility.Collapsed;

        // Columns: names, then for each group its runs (and an average if it has 2 or more runs)
        _table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var columns = new List<(BoardGroup Group, BoardRun? Run, bool First)>(); // Run null = the average of the group
        foreach (var g in groups)
        {
            var first = true;
            foreach (var run in g.Runs) { columns.Add((g, run, first)); first = false; }
            if (g.Runs.Count > 1) columns.Add((g, null, false));
        }
        foreach (var _ in columns) _table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 96 });

        var row = 0;
        void AddRow() => _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0: query titles over their runs. The columns of the current query get a band behind them.
        AddRow();
        Boxed(Cell("", right: false), 0, 0, top: true);
        var col = 1;
        foreach (var g in groups)
        {
            var span = g.Runs.Count + (g.Runs.Count > 1 ? 1 : 0);
            var title = Cell(g.Name + (g.IsClosed ? " (closed)" : g.IsCurrent ? " · this tab" : ""), bold: true, right: false, muted: g.IsClosed);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            title.ToolTip = FirstLines(g.Runs[^1].Sql);
            var host = Boxed(title, 0, col, span, groupStart: true, top: true);
            if (g.IsCurrent)
            {
                host.BorderThickness = new Thickness(host.BorderThickness.Left, 1, host.BorderThickness.Right, 2);
                host.SetResourceReference(Border.BorderBrushProperty, "Lean.AccentBrush");
                var band = new Border { IsHitTestVisible = false, Opacity = 0.3 };
                band.SetResourceReference(Border.BackgroundProperty, "Lean.SelectionBrush");
                Grid.SetRowSpan(band, 999);
                Place(band, 0, col, span, back: true);
            }
            col += span;
        }

        // Row 1: run headers
        AddRow();
        Boxed(Cell("", right: false), 1, 0);
        for (var c = 0; c < columns.Count; c++)
        {
            var (_, run, first) = columns[c];
            Boxed(run == null ? Cell("Average", muted: true, bold: true) : RunHeader(run), 1, c + 1, groupStart: first);
        }
        row = 2;

        foreach (var (groupName, metrics) in Rows)
        {
            // A section row across the table: QUERY, NETWORK, TIME, SERVER
            AddRow();
            var heading = new TextBlock { Text = groupName };
            heading.SetResourceReference(StyleProperty, "PanelHeading");
            var section = new Border { Child = heading, Padding = new Thickness(10, 10, 10, 4), BorderThickness = new Thickness(1, 0, 1, 1) };
            section.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
            section.SetResourceReference(Border.BorderBrushProperty, "Lean.GridRowLineBrush");
            Place(section, row++, 0, columns.Count + 1);

            foreach (var m in metrics)
            {
                AddRow();
                var name = Cell(m.Name, muted: true, right: false);
                name.ToolTip = m.Tip;
                Boxed(name, row, 0);
                for (var c = 0; c < columns.Count; c++)
                {
                    var (g, run, first) = columns[c];
                    TextBlock cell;
                    if (run == null)
                    {
                        var values = BoardRules.Averaged(g, across).Select(m.Value).OfType<double>().ToList();
                        cell = values.Count == 0 ? Cell("–", faint: true) : Cell(m.Text(values.Average()), muted: true);
                    }
                    else if (m.Value(run) is not { } value) cell = Cell("–", faint: true);
                    else
                    {
                        bool? faster = null;
                        if (m.MinChange < double.MaxValue && BoardRules.ComparedWith(g, run, across, m.Server) is { } before && m.Value(before) is { } then)
                            faster = BoardRules.Faster(value, then, m.MinChange);
                        cell = Cell((faster == null ? "" : faster == true ? "▼ " : "▲ ") + m.Text(value), good: faster);
                    }
                    Boxed(cell, row, c + 1, groupStart: first);
                }
                row++;
            }
        }
    }

    /// <summary>
    /// Puts a cell in the table, with grid lines the same as the result grids: right and bottom lines on each cell,
    /// a left line on the name column, and a stronger left line where the columns of a query start.
    /// </summary>
    private Border Boxed(FrameworkElement content, int row, int column, int span = 1, bool groupStart = false, bool top = false)
    {
        content.Margin = new Thickness(0);
        var strongLeft = groupStart && column > 0;
        var box = new Border
        {
            Child = content,
            Padding = new Thickness(10, 4, 10, 4),
            BorderThickness = new Thickness(column == 0 ? 1 : strongLeft ? 2 : 0, top ? 1 : 0, 1, 1)
        };
        box.SetResourceReference(Border.BorderBrushProperty, strongLeft ? "Lean.LineStrongBrush" : "Lean.GridRowLineBrush");
        Place(box, row, column, span);
        return box;
    }

    private FrameworkElement RunHeader(BoardRun run)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14, 2, 10, 2) };
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var label = Cell($"Run {run.Number} · {run.Stats.At:HH:mm}", bold: true);
        label.Margin = new Thickness(0);
        line.Children.Add(label);
        line.Children.Add(Pill(run.Mode));
        panel.Children.Add(line);
        if (run.SqlChanged)
        {
            var changed = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            changed.SetResourceReference(Border.BackgroundProperty, "Lean.CteBg");
            var text = new TextBlock { Text = "SQL changed", FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Lean.BusyBrush");
            changed.Child = text;
            panel.Children.Add(changed);
        }
        panel.ToolTip = (run.SqlChanged
            ? App.Settings.CompareAcrossSqlChanges
                ? "SQL changed since the previous run; still compared with it (Settings › Analyzers › Compare runs across SQL changes).\n\n"
                : "SQL changed since the previous run, so it isn't compared with it.\n\n"
            : "") + FirstLines(run.Sql);

        var menu = new ContextMenu();
        var remove = new MenuItem { Header = "Remove this run" };
        remove.Click += (_, _) => RunBoard.Remove(run);
        var copy = new MenuItem { Header = "Copy its SQL" };
        copy.Click += (_, _) => ClipboardText.Copy(run.Sql);
        menu.Items.Add(remove);
        menu.Items.Add(copy);
        panel.ContextMenu = menu;
        panel.Background = Brushes.Transparent; // right-click at any position on the header
        return panel;
    }

    private static readonly Geometry Bolt = Geometry.Parse("M 4.5,0 L 0,5.8 L 3.1,5.8 L 2.3,10 L 7,3.9 L 3.9,3.9 Z");

    /// <summary>Analyzer (outline) or Detailed (filled) with a bolt: the Execute ▾ entry that made the run.</summary>
    private static Border Pill(RunMode mode)
    {
        var detailed = mode == RunMode.Detailed;
        var text = new TextBlock { Text = detailed ? "Detailed" : "Analyzer", FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        // A drawn bolt. The ⚡ character uses an emoji font, and it looks bad at this size.
        var bolt = new System.Windows.Shapes.Path
        {
            Data = Bolt,
            Width = 7, Height = 10, Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(bolt);
        content.Children.Add(text);
        var pill = new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 8, 2), Margin = new Thickness(6, 0, 0, 0),
            BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Child = content,
            ToolTip = detailed ? "Execute with Detailed Performance Analyzer" : "Execute with Performance Analyzer"
        };
        var ink = detailed ? "Lean.OnAccentBrush" : "Lean.AccentBrush";
        pill.SetResourceReference(Border.BorderBrushProperty, "Lean.AccentBrush");
        if (detailed) pill.SetResourceReference(Border.BackgroundProperty, "Lean.AccentBrush");
        text.SetResourceReference(TextBlock.ForegroundProperty, ink);
        bolt.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, ink);
        return pill;
    }

    private void Place(UIElement element, int row, int column, int span = 1, bool back = false)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
        if (back) _table.Children.Insert(0, element);
        else _table.Children.Add(element);
    }

    private static TextBlock Cell(string text, bool muted = false, bool bold = false, bool right = true, bool faint = false, bool? good = null)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            Margin = new Thickness(right ? 14 : 0, 3, right ? 10 : 0, 3), // right padding keeps numbers away from the edge of the band
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        t.SetResourceReference(TextBlock.ForegroundProperty,
            good == true ? "Lean.GoodBrush" : good == false ? "Lean.ErrorBrush"
            : faint ? "Lean.SubtleTextBrush" : muted ? "Lean.MutedBrush" : "Lean.TextBrush");
        return t;
    }

    private static string Ms(double ms) => PlanFormat.Time(TimeSpan.FromMilliseconds(ms));

    private static string FirstLines(string sql)
    {
        var lines = sql.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).Take(4).ToList();
        return string.Join("\n", lines) + (sql.Split('\n').Count(l => l.Trim().Length > 0) > 4 ? "\n…" : "");
    }
}
