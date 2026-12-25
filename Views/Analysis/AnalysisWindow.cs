using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LeanSQL.Services;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

public enum AnalysisTab { Overview, SchemaMap }

/// <summary>
/// The SQL that the window wants in a new query tab of the main window. If <see cref="Run"/> is true, the SQL runs
/// immediately.
/// </summary>
public sealed record AnalysisQuery(string Sql, bool Run);

/// <summary>
/// The database analysis window (1.14): the Overview and the Schema map of one database, both from one catalog read.
/// You can cancel the read
/// at all times. Leave out (for each server and database, in the settings) removes items from all numbers and drawings.
/// </summary>
public sealed class AnalysisWindow : Window
{
    private readonly RunLifetime _run = new();
    private readonly Subscriptions _events = new();
    private readonly DispatcherTimer _elapsedTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Stopwatch _elapsed = new();

    private readonly SegmentGroup _tabs;
    private readonly TextBlock _stamp = AnalysisUi.Text("", "Lean.SubtleTextBrush", 12);
    private readonly WrapPanel _chips = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _filter = new() { Width = 200, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), ToolTip = "Filter by table or column name" };
    private readonly Button _refresh, _openQuery, _export;

    private readonly Border _status = new() { Padding = new Thickness(24) };
    private readonly TextBlock _statusText = AnalysisUi.Text("", size: 15);
    private readonly TextBlock _statusDetail = AnalysisUi.Text("", "Lean.SubtleTextBrush", 12);
    private readonly Button _statusButton;
    private Action _statusAction = () => { };

    private readonly OverviewView _overview;
    private readonly SchemaMapView _map;

    private DatabasePicture? _full;
    private List<string> _leaveOut;
    private AnalysisTab _tab;
    private bool _reading, _closed;

    public AnalysisWindow(ServerSession session, string database, AnalysisTab tab)
    {
        Session = session;
        Database = database;
        _tab = tab;
        _leaveOut = LeaveOut.For(App.Settings, session.Server, database).ToList();

        Title = $"Database Analyzer · {database} — {session.Server} — LeanSQL";
        Width = 1280;
        Height = 820;
        MinWidth = 860;
        MinHeight = 560;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Lean.AppBg");
        SetResourceReference(ForegroundProperty, "Lean.TextBrush");
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Resources/LeanSQL.ico")); }
        catch (Exception) { /* the window can operate without an icon */ }

        _overview = new OverviewView(this);
        _map = new SchemaMapView(this);

        // Toolbar
        _tabs = new SegmentGroup(["Overview", "Schema map"], (int)tab, i => SwitchTo((AnalysisTab)i));
        var name = AnalysisUi.Text(database, size: 14, weight: FontWeights.SemiBold);
        name.Margin = new Thickness(4, 0, 8, 0);
        var leaveLabel = AnalysisUi.Text("Leave out:", "Lean.SubtleTextBrush", 12);
        leaveLabel.Margin = new Thickness(18, 0, 4, 0);

        _refresh = AnalysisUi.SmallButton("⟳ Refresh", () => _ = ReadAsync(), "Read the catalog again");
        _openQuery = AnalysisUi.SmallButton("Open query", () => QueryRequested?.Invoke(this, new AnalysisQuery(CatalogSql.OpenQuery, false)),
            "Open the column query in a new query tab");
        _export = AnalysisUi.SmallButton("Export ▾", ShowExportMenu, "Save this tab's data as CSV (or the map as a picture)");

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_filter);
        right.Children.Add(_refresh);
        right.Children.Add(_openQuery);
        right.Children.Add(_export);

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_tabs);
        left.Children.Add(name);
        left.Children.Add(_stamp);
        left.Children.Add(leaveLabel);
        left.Children.Add(_chips);

        var bar = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(left);
        var barHost = new Border { Child = bar, Padding = new Thickness(10, 7, 10, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
        barHost.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        barHost.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");

        // Read / error state, over the tabs
        _statusButton = AnalysisUi.SmallButton("Cancel", () => _statusAction());
        _statusButton.Margin = new Thickness(0, 14, 0, 0);
        _statusButton.HorizontalAlignment = HorizontalAlignment.Center;
        var statusStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 640 };
        _statusText.HorizontalAlignment = HorizontalAlignment.Center;
        _statusText.TextWrapping = TextWrapping.Wrap;
        _statusDetail.HorizontalAlignment = HorizontalAlignment.Center;
        _statusDetail.TextWrapping = TextWrapping.Wrap;
        _statusDetail.Margin = new Thickness(0, 6, 0, 0);
        statusStack.Children.Add(_statusText);
        statusStack.Children.Add(_statusDetail);
        statusStack.Children.Add(_statusButton);
        _status.Child = statusStack;
        _status.SetResourceReference(Border.BackgroundProperty, "Lean.AppBg");

        var body = new Grid();
        body.Children.Add(_overview);
        body.Children.Add(_map);
        body.Children.Add(_status);

        var root = new DockPanel();
        DockPanel.SetDock(barHost, Dock.Top);
        root.Children.Add(barHost);
        root.Children.Add(body);
        Content = root;

        Theme.Attach(this);
        _elapsedTimer.Tick += (_, _) => _statusDetail.Text = $"{_elapsed.Elapsed.TotalSeconds:0.0} s";
        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            var text = _filter.Text.Trim();
            _overview.ApplyFilter(text);
            _map.ApplyFilter(text);
        };
        _filter.TextChanged += (_, _) => { _filterTimer.Stop(); _filterTimer.Start(); };

        _overview.ShowOnMapRequested += (_, id) => { SwitchTo(AnalysisTab.SchemaMap); _map.Centre(id); };

        Closed += (_, _) =>
        {
            _closed = true;
            _run.Cancel();
            _elapsedTimer.Stop();
            _filterTimer.Stop();
            _events.Dispose();
        };

        ShowTab();
        RenderChips();
        Loaded += (_, _) => _ = ReadAsync();
    }

    public ServerSession Session { get; }
    public string Database { get; }

    /// <summary>The picture after Leave out. Null until the first read is complete.</summary>
    internal DatabasePicture? Picture { get; private set; }

    public event EventHandler<AnalysisQuery>? QueryRequested;

    internal Subscriptions Events => _events;

    internal void RequestQuery(AnalysisQuery query) => QueryRequested?.Invoke(this, query);

    /// <summary>Brings the window to the front on <paramref name="tab"/> (and opens it the first time).</summary>
    public void Show(AnalysisTab tab)
    {
        SwitchTo(tab);
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void SwitchTo(AnalysisTab tab)
    {
        _tab = tab;
        _tabs.Select((int)tab);
        ShowTab();
    }

    private void ShowTab()
    {
        _overview.Visibility = _tab == AnalysisTab.Overview ? Visibility.Visible : Visibility.Collapsed;
        _map.Visibility = _tab == AnalysisTab.SchemaMap ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────────────────────── reading ─────────────────────────────

    private async Task ReadAsync()
    {
        if (_reading || _closed) return;
        _reading = true;
        var token = _run.Begin();
        SetBusy(true);
        ShowStatus("Reading the catalog…", "0.0 s", "Cancel", () => _run.Cancel());
        _elapsed.Restart();
        _elapsedTimer.Start();
        try
        {
            var picture = await Task.Run(() => CatalogReader.ReadAsync(Session, Database, token), token);
            _elapsed.Stop();
            _full = picture;
            _stamp.Text = $"read {DateTime.Now:HH:mm} · {_elapsed.Elapsed.TotalSeconds:0.0} s · catalog only";
            HideStatus();
            ApplyLeaveOut();
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Cancelled: a first read closes the window (there is nothing to show). A refresh keeps the last picture.
            if (_closed) return;
            if (_full == null) { _closed = true; Close(); return; }
            HideStatus();
        }
        catch (Exception ex)
        {
            if (_closed) return;
            ShowStatus("Couldn't read the catalog", ex.Message, "Try again", () => _ = ReadAsync());
        }
        finally
        {
            _elapsedTimer.Stop();
            _run.End();
            _reading = false;
            if (!_closed) SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _refresh.IsEnabled = !busy;
        _export.IsEnabled = !busy && _full != null;
    }

    private void ShowStatus(string text, string detail, string button, Action action)
    {
        _statusText.Text = text;
        _statusDetail.Text = detail;
        _statusButton.Content = button;
        _statusAction = action;
        _status.Visibility = Visibility.Visible;
    }

    private void HideStatus() => _status.Visibility = Visibility.Collapsed;

    // ───────────────────────────── leave out ─────────────────────────────

    private void ApplyLeaveOut()
    {
        if (_full == null) return;
        Picture = LeaveOut.Apply(_full, _leaveOut);
        RenderChips();
        _overview.ShowPicture();
        _map.ShowPicture();
    }

    private void SetLeaveOut(List<string> schemas)
    {
        _leaveOut = schemas;
        LeaveOut.Store(App.Settings, Session.Server, Database, schemas);
        App.Settings.Save();
        if (_full == null) RenderChips(); else ApplyLeaveOut();
    }

    private void RenderChips()
    {
        _chips.Children.Clear();
        foreach (var schema in _leaveOut)
        {
            var s = schema;
            var chip = AnalysisUi.SmallButton($"{s}  ✕", () => SetLeaveOut(_leaveOut.Where(x => !string.Equals(x, s, StringComparison.OrdinalIgnoreCase)).ToList()),
                $"Bring {s} back");
            chip.Margin = new Thickness(0, 0, 4, 0);
            _chips.Children.Add(chip);
        }
        var add = AnalysisUi.SmallButton("+ schema", ShowAddSchemaMenu, "Leave another schema out");
        add.Margin = new Thickness(0);
        add.IsEnabled = _full != null;
        _chips.Children.Add(add);
        if (_leaveOut.Count == 0)
        {
            var none = AnalysisUi.Text("nothing", "Lean.MutedBrush", 12);
            none.Margin = new Thickness(0, 0, 6, 0);
            _chips.Children.Insert(0, none);
        }
    }

    private void ShowAddSchemaMenu()
    {
        if (_full == null) return;
        var menu = new ContextMenu();
        foreach (var schema in _full.Schemas.Where(s => !_leaveOut.Contains(s, StringComparer.OrdinalIgnoreCase)))
        {
            var s = schema;
            var count = _full.Tables.Count(t => string.Equals(t.Schema, s, StringComparison.OrdinalIgnoreCase));
            var item = new MenuItem { Header = AccessKeys.Literal($"{s}  ({count} tables)") };
            item.Click += (_, _) => SetLeaveOut(_leaveOut.Append(s).ToList());
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Every schema is left out", IsEnabled = false });
        OpenMenu(menu, _chips.Children[^1] as FrameworkElement);
    }

    // ───────────────────────────── export ─────────────────────────────

    private void ShowExportMenu()
    {
        if (Picture == null) return;
        IAnalysisView view = _tab == AnalysisTab.Overview ? _overview : _map;
        var menu = new ContextMenu();
        foreach (var (label, run) in view.ExportChoices)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        OpenMenu(menu, _export);
    }

    internal static void OpenMenu(ContextMenu menu, FrameworkElement? under)
    {
        menu.PlacementTarget = under;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
