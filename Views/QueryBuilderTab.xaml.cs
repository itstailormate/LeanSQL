using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Explorer;
using LeanSQL.Services;
using LeanSQL.Services.Plans;
using LeanSQL.Views.Builder;
using Microsoft.Data.SqlClient;
using Path = System.Windows.Shapes.Path;
using Condition = LeanSQL.Builder.Condition; // not System.Windows.Condition

namespace LeanSQL.Views;

/// <summary>A request to open the SQL of the builder in a query tab.</summary>
public sealed record QueryRequest(string Sql, string? Database);

/// <summary>
/// The visual query builder. The <see cref="Query"/> is the only source of data. The strip shows the CTEs and the
/// parts of the result as chips. The canvas draws the selected block
/// (sources, joins), and the right panel shows its columns, WHERE, HAVING and ORDER BY. The flow view
/// shows the full statement step by step. The app draws all items on the screen again from the model.
/// </summary>
public partial class QueryBuilderTab : UserControl, IRunnableTab, ISavableTab
{
    private static int _counter;

    private readonly Query _query;
    private readonly Dictionary<BuilderTable, TableBox> _boxes = new();
    private readonly JoinLines _joinLines;
    private readonly Subscriptions _events = new();
    private readonly FlowDiagram _flow;
    private readonly BlockStrip _strip;
    private readonly string _title;
    private QueryBlock _block;
    private Refresh _pending;
    private string? _notice; // the next redraw shows it one time (for example "2 joins added from foreign keys")
    private bool _redrawQueued;
    private readonly DispatcherTimer _rawColumnsTimer;

    /// <summary>
    /// The items to draw again. Sql: an edit in a row (a value, an alias, a dropdown). Thus, only the
    /// SQL and the flow change. Structure: the shape of the model changed. Thus, the app also builds the boxes, panels and the strip again.
    /// The app applies the two together on the next dispatcher pass. It never applies them while the
    /// control that caused them still handles its event.
    /// </summary>
    [Flags]
    private enum Refresh { None = 0, Sql = 1, Structure = 2 }

    public ServerSession Session { get; }
    public string Header => _title;
    public string Title => _title;
    public string HeaderToolTip => _query.Database is { } db ? $"{Session.Server} · {db}" : Session.Server;

    // Runs here (Execute, previews): the results panel below the SQL does the work.
    /// <summary>
    /// The database of the query (the database of its first table). If there is no table, the database of the last
    /// results.
    /// </summary>
    public string Database => _query.Database ?? Results.Database;
    private ResultsPanel Results => ResultsArea.Results;
    ResultsPanel IRunnableTab.Results => Results;

    /// <summary>The run state or the counters changed (the header itself never changes).</summary>
    public event EventHandler? StateChanged;

    /// <summary>"Open in new query": the main window opens a query tab with the SQL.</summary>
    public event EventHandler<QueryRequest>? QueryRequested;

    /// <param name="query">An imported query to open. If null, the method makes a new, empty query.</param>
    public QueryBuilderTab(ServerSession session, Query? query = null)
    {
        InitializeComponent();
        _joinLines = new JoinLines(Surface, EditJoin, EditApply);
        ExecuteButton.Run += ExecuteButton_Run;
        Session = session;
        _title = $"Visual Query {++_counter}";
        _query = query ?? new Query();
        _block = _query.Parts[0];
        SqlEditor.Configure(SqlView);
        SqlEditor.Configure(RawEditor);
        _rawColumnsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _rawColumnsTimer.Tick += (_, _) =>
        {
            _rawColumnsTimer.Stop();
            UpdateRawColumns();
        };
        RawEditor.TextChanged += (_, _) =>
        {
            if (!_block.IsRaw || RawEditor.Text == _block.RawSql) return;
            _block.RawSql = RawEditor.Text;
            Invalidate(Refresh.Sql);
            _rawColumnsTimer.Stop();
            _rawColumnsTimer.Start();
        };
        _events.OnThemeChanged(OnThemeChanged);

        _flow = new FlowDiagram(FlowSurface);
        _flow.StepSelected += (_, _) => ShowStepSql();
        _flow.OpenRequested += (_, block) => SwitchTo(block);

        _strip = new BlockStrip(Strip);
        _strip.OpenRequested += (_, block) => SwitchTo(block);
        _strip.RenameRequested += (_, block) => RenameBlock(block);
        _strip.RemoveRequested += (_, block) => RemoveBlock(block);
        _strip.AddSubselectRequested += (_, _) => AddSubselect();
        _strip.AddApplyRequested += (_, _) => AddApply();

        RightPanel.SqlChanged += (_, _) => Invalidate(Refresh.Sql);
        RightPanel.OpenRequested += (_, block) => SwitchTo(block);
        RightPanel.CollationSource = async () => await Metadata.GetCollationsAsync(Session);

        Results.Attach(session, _query.Database ?? session.DefaultDatabase);
        Results.StateChanged += (_, _) =>
        {
            // One query at a time. Execute and the previews wait while it runs. The border shows the result.
            ExecuteButton.IsEnabled = PreviewButton.IsEnabled = PreviewStepButton.IsEnabled = !Results.IsRunning;
            ExecuteFrame.State = Results.RunState;
            StateChanged?.Invoke(this, EventArgs.Empty);
        };
        RightPanel.FoldRequested += (_, _) => FoldSidePanel(true);
        SetUpPanes();
        Results.ErrorLineActivated += (_, line) => GoToSqlLine(line);

        _query.Changed += (_, _) => Invalidate(Refresh.Structure);
        CanvasMode.IsChecked = true; // Mode_Checked draws all items
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        SqlEditor.ApplyTheme(SqlView);
        SqlEditor.ApplyTheme(RawEditor);
    }

    private bool IsFlow => FlowMode.IsChecked == true;

    // ───────────────────────────── adding sources ─────────────────────────────

    /// <summary>Adds a table at <paramref name="at"/> (or at the next free position), and joins it on all real foreign keys.</summary>
    public async Task AddTableAsync(string database, string schema, string name, Point? at = null)
    {
        var block = _block; // the user can change the block while the columns load
        List<Metadata.ColumnInfo> columns;
        try
        {
            columns = await Metadata.GetColumnsAsync(Session, database, schema, name);
        }
        catch (SqlException ex)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Warning, $"Couldn't add {schema}.{name}", ex.Message);
            return;
        }

        var position = at ?? NextFreeSpot(block);
        var table = block.AddTable(database, schema, name,
            BuilderCatalog.ToBuilder(columns),
            position.X, position.Y);

        await JoinOnForeignKeysAsync(block, table);
    }

    public Task AddTableAsync(ExplorerNode node, Point? at = null) =>
        AddTableAsync(node.Database!, node.Schema!, node.ObjectName!, at);

    private static Point NextFreeSpot(QueryBlock block)
    {
        var n = block.Tables.Count;
        return new Point(40 + n % 4 * (TableBox.BoxWidth + 50), 30 + n / 4 * 320 + n % 4 * 16);
    }

    /// <summary>Real foreign keys between the new table and the tables already in the block become INNER joins.</summary>
    private async Task JoinOnForeignKeysAsync(QueryBlock block, BuilderTable table)
    {
        List<Metadata.ForeignKey> keys;
        try { keys = await Metadata.GetForeignKeysAsync(Session, table.Database, table.Schema, table.Name); }
        catch (SqlException) { return; } // suggestions are optional: never stop the addition of the table

        var added = 0;
        foreach (var fk in keys)
        {
            var isFrom = table.Is(table.Database, fk.FromSchema, fk.FromTable);
            var other = block.Tables.FirstOrDefault(t => t != table &&
                (isFrom ? t.Is(table.Database, fk.ToSchema, fk.ToTable) : t.Is(table.Database, fk.FromSchema, fk.FromTable)));
            if (other == null || block.JoinBetween(table, other) != null) continue;

            var from = isFrom ? table : other;
            var to = isFrom ? other : table;
            block.SetJoin(new Join
            {
                First = from,
                Second = to,
                Kind = JoinKind.Inner,
                Conditions = fk.Columns.Select(c => new ColumnCondition
                {
                    Left = new ColumnRef(from, c.From),
                    RightColumn = new ColumnRef(to, c.To)
                }).ToList<Condition>()
            });
            added++;
        }

        if (added > 0 && block == _block)
            _notice = $"{added} join{(added == 1 ? "" : "s")} added from foreign keys. Click a line to change or remove it.";
    }

    // ───────────────────────────── blocks ─────────────────────────────

    /// <summary>Shows <paramref name="block"/> on the canvas and in the right panel.</summary>
    private void SwitchTo(QueryBlock block)
    {
        if (block != _block)
        {
            _block = block;
            ClearCanvas();
            CanvasScroller.ScrollToHome();
        }
        if (IsFlow) CanvasMode.IsChecked = true; // Mode_Checked draws again
        else Invalidate(Refresh.Structure);
    }

    private void ClearCanvas()
    {
        foreach (var box in _boxes.Values) Surface.Children.Remove(box);
        _boxes.Clear();
        _joinLines.Clear();
    }

    private void AddSubselect()
    {
        var sub = _query.NewSubquery(_block);
        var spot = NextFreeSpot(_block);
        _block.AddSource(sub, spot.X, spot.Y);
        SwitchTo(sub);
    }

    private void RenameBlock(QueryBlock block)
    {
        var kind = block.Role == BlockRole.Cte ? "CTE" : "subselect";
        var name = ThemedDialog.AskText(Window.GetWindow(this), $"Rename {kind}", $"Name of the {kind} in the query.", block.Name ?? "");
        if (name != null && !_query.Rename(block, name))
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Warning, "Name not changed",
                "The name can't be empty" + (block.Role == BlockRole.Cte ? " or the same as another CTE's." : "."));
    }

    private void RemoveBlock(QueryBlock block)
    {
        var owner = Window.GetWindow(this);
        if (block.Role == BlockRole.Cte)
        {
            var detail = _query.UsesCte(block) ? "Sources that read from it are removed too." : "Nothing reads from it yet.";
            if (ThemedDialog.Confirm(owner, DialogKind.Question, $"Remove CTE {block.Name}?", detail, "Remove", "Keep"))
                NoteRemoved(_query.RemoveCte(block), block.Name);
        }
        else if (block.Role == BlockRole.Subquery)
        {
            var usedBy = block.Parent!.Tables.Any(t => t.Block == block) ? "Its box on the canvas" : "The filter that uses it";
            if (ThemedDialog.Confirm(owner, DialogKind.Question, $"Remove subselect {block.Name}?",
                    $"{usedBy} in {_query.Label(block.Parent!)} is removed too.", "Remove", "Keep"))
                NoteRemoved(_query.RemoveSubquery(block), block.Name);
        }
        else if (block.Role == BlockRole.Part && _query.Parts.Count > 1)
        {
            if (block.Tables.Count == 0 ||
                ThemedDialog.Confirm(owner, DialogKind.Question, $"Remove {_query.Label(block)}?", "Its tables, joins and filters are removed.", "Remove", "Keep"))
                _query.RemovePart(block);
        }
    }

    /// <summary>The next redraw tells the user which calls went with a source.</summary>
    private void NoteRemoved(IReadOnlyList<BuilderTable> calls, string? source)
    {
        if (calls.Count == 0) return;
        var reads = calls.Count == 1 ? "it reads" : "they read";
        _notice = $"Also removed: {string.Join(", ", calls.Select(c => c.Alias))}, because {reads} from {source}.";
    }

    /// <summary>Removes a source from the canvas. The next redraw tells the user what went with it, and what still uses it.</summary>
    private void RemoveSource(QueryBlock block, BuilderTable table)
    {
        NoteRemoved(block.RemoveTable(table), table.Alias);
        if (AliasUse.InSubselects(_query, block, table.Alias) is not { Count: > 0 } users) return;
        var note = $"{string.Join(", ", users)} still use{(users.Count == 1 ? "s" : "")} {table.Alias}, which is no longer there.";
        _notice = _notice == null ? note : $"{_notice} {note}";
    }

    // ───────────────────────────── APPLY ─────────────────────────────

    /// <summary>"+ Apply": a new function call in the block on the canvas.</summary>
    private void AddApply()
    {
        var block = _block;
        if (ApplyDialog.Show(Window.GetWindow(this), Session, Database, block, existing: null).Edit is not { } edit) return;
        var spot = NextFreeSpot(block);
        block.AddApply(edit.Kind, edit.Call, edit.Columns, spot.X, spot.Y, edit.ColumnsKnown);
    }

    /// <summary>A click on an APPLY line, or a double-click on the box of a call. For a subselect: the "Use as" menu.</summary>
    private void EditApply(BuilderTable table)
    {
        var block = _block;
        if (table.Call == null)
        {
            var menu = new ContextMenu { PlacementTarget = Surface, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            TableBox.AddUseAs(menu, table, kind => UseAs(block, table, kind));
            menu.IsOpen = true;
            return;
        }

        var (edit, remove) = ApplyDialog.Show(Window.GetWindow(this), Session, Database, block, table);
        if (remove) RemoveSource(block, table);
        if (edit == null) return;

        var sorts = _query.OrderBy.Count;
        var change = block.UpdateApply(table, edit.Kind, edit.Call, edit.Columns, edit.ColumnsKnown);
        ForgetBox(table);
        var notes = new List<string>();
        var removed = change.Removed + sorts - _query.OrderBy.Count; // the change also removes the sorts
        if (removed > 0)
            notes.Add($"Removed {removed} item{(removed == 1 ? "" : "s")} (outputs, conditions or sorts) " +
                      $"on columns that {table.Alias} no longer has.");
        if (change.Broken.Count > 0)
            notes.Add($"{string.Join(", ", change.Broken.Select(t => t.Alias))} still read{(change.Broken.Count == 1 ? "s" : "")} " +
                      $"a column that {table.Alias} no longer has. Edit the call.");
        if (notes.Count > 0) _notice = string.Join(" ", notes);
    }

    /// <summary>A subselect as a joined source, or with CROSS APPLY or OUTER APPLY.</summary>
    private void UseAs(QueryBlock block, BuilderTable subselect, ApplyKind kind)
    {
        if (kind == subselect.Apply) return;
        if (subselect.Apply == ApplyKind.None)
        {
            var owner = Window.GetWindow(this);
            if (!block.Tables.Any(t => t != subselect && t.Apply == ApplyKind.None))
            {
                ThemedDialog.Notify(owner, DialogKind.Info, "An APPLY needs another source",
                    "It runs once for every row of the sources before it. Add a table or a CTE first.");
                return;
            }
            var joins = block.Joins.Count(j => j.Touches(subselect));
            if (joins > 0 && !ThemedDialog.Confirm(owner, DialogKind.Question, $"Use {subselect.Alias} with {SqlGenerator.ApplyText(kind)}?",
                    $"An APPLY has no ON, so its {(joins == 1 ? "join is" : $"{joins} joins are")} removed. " +
                    "Filter inside the subselect instead, for example with = and the outer column.", "Remove and change", "Keep"))
                return;
        }
        else if (kind == ApplyKind.None)
        {
            var sql = SqlGenerator.Block(_query, subselect.Block!);
            var outer = block.Tables.Where(t => t != subselect && AliasUse.Uses(sql, t.Alias)).Select(t => t.Alias).ToList();
            if (outer.Count > 0 && !ThemedDialog.Confirm(Window.GetWindow(this), DialogKind.Warning, $"Use {subselect.Alias} as a joined source?",
                    $"Its SQL uses {string.Join(", ", outer)}, and only an APPLY can do that. The query fails until you change it.",
                    "Change anyway", "Keep"))
                return;
        }
        block.SetApply(subselect, kind);
        ForgetBox(subselect);
    }

    /// <summary>The next redraw makes the box again, because its name or its menu changed.</summary>
    private void ForgetBox(BuilderTable table)
    {
        if (!_boxes.Remove(table, out var box)) return;
        Surface.Children.Remove(box);
    }

    // ───────────────────────────── model → screen ─────────────────────────────

    private void Invalidate(Refresh what)
    {
        var queued = _pending != Refresh.None;
        _pending |= what;
        if (!queued) Dispatcher.BeginInvoke(DispatcherPriority.Background, Flush);
    }

    private void Flush()
    {
        var what = _pending;
        _pending = Refresh.None;
        if (what.HasFlag(Refresh.Structure))
        {
            RenderStructure();
            StateChanged?.Invoke(this, EventArgs.Empty); // the database can change with the tables
        }
        RenderSql();
    }

    private void RenderStructure()
    {
        if (!_query.AllBlocks().Contains(_block))
        {
            _block = _query.Parts[0]; // the visible block was removed
            ClearCanvas();
        }
        ApplyLayout();
        SyncBoxes();
        RightPanel.Render(_query, _block);
        _strip.Render(_query, _block);
        LoadOptions();
        ScheduleRedraw();
        UpdateHint();
    }

    /// <summary>
    /// The visible item: the flow, or the canvas of the selected block, or (for a SELECT that an import kept as
    /// written) its SQL in an editor.
    /// </summary>
    private void ApplyLayout()
    {
        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        var flow = IsFlow;
        var raw = !flow && _block.IsRaw;

        FlowView.Visibility = FlowActions.Visibility = Show(flow);
        CanvasView.Visibility = CanvasActions.Visibility = Show(!flow);
        SidePanelHost.Visibility = Show(!flow && !raw);
        OptionsBar.Visibility = CanvasScroller.Visibility = Show(!raw);
        RawPanel.Visibility = Show(raw);

        if (!raw) return;
        RawReasonText.Text = $"{_query.Label(_block)} is kept as written, because {_block.RawReason ?? "Visual Query can't show it"}. " +
                             "Edit it here: its columns update as you type. Once Visual Query can show it, try building it visually.";
        if (RawEditor.Text != _block.RawSql) RawEditor.Text = _block.RawSql!;
    }

    private void RenderSql()
    {
        if (IsFlow)
        {
            _flow.Render(_query);
            ShowStepSql();
        }
        else
        {
            SqlView.Text = UserSql();
        }
    }

    private void UpdateHint()
    {
        if (_block.IsRaw)
            Hint.Visibility = Visibility.Collapsed;
        else if (_notice != null)
        {
            ShowHint(string.Join(" ", new[] { _notice, NotWrittenHint() }.OfType<string>()));
            _notice = null;
        }
        else if (_block.Tables.Count == 0)
            ShowHint(_block.Role switch
            {
                BlockRole.Cte => $"Build the CTE “{_block.Name}” here: drag tables from the explorer. Double-click its chip above to rename it.",
                BlockRole.Subquery => $"Build the subselect here; for IN (subselect), tick the one column to compare. It belongs to {_query.Label(_block.Parent!)}: click that chip in the strip to go back.",
                _ => "Drag tables here from the explorer, or right-click a table → Add to Visual Query." +
                     (_query.Ctes.Count > 0 ? " Drag a CTE chip from the strip to use it." : "")
            });
        else if (NotWrittenHint() is { } notWritten)
            ShowHint(notWritten);
        else if (_block.Joins.Count == 0 && _block.Tables.Count(t => t.Apply == ApplyKind.None) > 1)
            ShowHint("Drag a column onto a column of another source to join them.");
        else
            Hint.Visibility = Visibility.Collapsed;
    }

    /// <summary>A join that is not in the SQL, because the FROM clause has no ON clause for it. Null if there is no such join.</summary>
    private string? NotWrittenHint() =>
        _block.Tables.Count > 0 && FromPlan.For(_block).NotWritten is [var join, ..]
            ? $"The join between {join.First.Alias} and {join.Second.Alias} can't be written. Join one of them to another source."
            : null;

    private void ShowHint(string text)
    {
        HintText.Text = text;
        Hint.Visibility = Visibility.Visible;
    }

    /// <summary>One box for each source of the block. Adds boxes for new sources, and removes the boxes of removed sources.</summary>
    private void SyncBoxes()
    {
        foreach (var gone in _boxes.Keys.Where(t => !_block.Tables.Contains(t)).ToList())
        {
            Surface.Children.Remove(_boxes[gone]);
            _boxes.Remove(gone);
        }

        var block = _block;
        foreach (var table in block.Tables.Where(t => !_boxes.ContainsKey(t)))
        {
            var box = new TableBox(block, table);
            Panel.SetZIndex(box, 1);
            box.MoveTo(table.X, table.Y);
            box.AnchorsChanged += (_, _) =>
            {
                DrawJoins();
                GrowSurface();
            };
            box.ColumnsLinked += (_, link) => LinkColumns(link.Dragged, link.Target);
            box.RemoveRequested += (_, _) => RemoveSource(block, table);
            box.RenameRequested += (_, _) => RenameAlias(table);
            box.OpenRequested += (_, _) => { if (table.Block != null) SwitchTo(table.Block); };
            box.RenameBlockRequested += (_, _) => { if (table.Block != null) RenameBlock(table.Block); };
            box.EditApplyRequested += (_, _) => EditApply(table);
            box.UseAsRequested += (_, kind) => UseAs(block, table, kind);
            _boxes[table] = box;
            Surface.Children.Add(box);
        }

        foreach (var box in _boxes.Values) box.RefreshRows();
    }

    private void LoadOptions()
    {
        DistinctBox.IsChecked = _block.Distinct; // changes from code do not raise Click
        TopValueBox.Text = _block.TopValue;    // TopValue_Changed ignores it: nothing changed
        TopBox.IsChecked = _block.UseTop;
        PercentBox.IsChecked = _block.TopPercent;
        TiesBox.IsChecked = _block.TopWithTies;
        TopValueBox.IsEnabled = PercentBox.IsEnabled = TiesBox.IsEnabled = _block.UseTop;

        if (_block.IsGrouped)
        {
            var keys = _block.Outputs.Count(o => o.Agg == Aggregate.None);
            var aggregates = _block.Outputs.Count - keys;
            GroupSummary.Text = $"Σ Grouped · {keys} group column{(keys == 1 ? "" : "s")} · {aggregates} aggregate{(aggregates == 1 ? "" : "s")}";
        }
        else GroupSummary.Text = "";
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        _block.Distinct = DistinctBox.IsChecked == true;
        _block.UseTop = TopBox.IsChecked == true;
        _block.TopPercent = PercentBox.IsChecked == true;
        _block.TopWithTies = TiesBox.IsChecked == true;
        _query.NotifyChanged();
    }

    private void TopValue_Changed(object sender, TextChangedEventArgs e)
    {
        if (TopValueBox.Text == _block.TopValue) return;
        _block.TopValue = TopValueBox.Text;
        Invalidate(Refresh.Sql);
    }

    // ───────────────────────────── canvas / flow ─────────────────────────────

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsFlow)
        {
            SqlTitle.Text = "GENERATED SQL";
            SqlSubtitle.Text = "   updates as you build · read-only";
        }
        Invalidate(Refresh.Structure);
    }

    private void ShowStepSql()
    {
        var step = _flow.Selected;
        SqlTitle.Text = "SELECTED";
        SqlSubtitle.Text = "   " + StepLabel(step);
        SqlView.Text = SqlGenerator.StepText(_query, step.Stage, step.Block);
        EditStepButton.IsEnabled = step.Block != null;
    }

    private string StepLabel(FlowStep step)
    {
        var stage = step.Stage switch
        {
            FlowStage.Cte => "CTE",
            FlowStage.Sources => "Sources & joins",
            FlowStage.Subquery => "Subselect",
            FlowStage.Filter => "Filter",
            FlowStage.Group => "Grouping",
            FlowStage.Columns => "Columns",
            FlowStage.Combine => "Combine",
            FlowStage.Sort => "Sort",
            _ => "Result · the whole query"
        };
        return step.Block == null ? stage : $"{stage} · {_query.Label(step.Block)}";
    }

    private void EditStep_Click(object sender, RoutedEventArgs e) => SwitchTo(_flow.Selected.Block ?? _query.Parts[0]);

    private void PreviewStep_Click(object sender, RoutedEventArgs e)
    {
        if (_query.IsEmpty) return;
        var step = _flow.Selected;
        _ = RunHereAsync(SqlGenerator.PreviewUpTo(_query, step.Stage, step.Block), RunMode.Preview);
    }

    /// <summary>The canvas keeps space after the box that is farthest away. Thus, it operates like an open plane.</summary>
    private void GrowSurface()
    {
        const double room = 1500;
        var right = _block.Tables.Select(t => t.X + TableBox.BoxWidth).DefaultIfEmpty(0).Max();
        var bottom = _boxes.Values.Select(b => b.Table.Y + b.ActualHeight).DefaultIfEmpty(0).Max();
        Surface.Width = Math.Max(4000, right + room);
        Surface.Height = Math.Max(3000, bottom + room);
    }

    // ───────────────────────────── join lines ─────────────────────────────

    /// <summary>Join lines need the layout of the boxes first. Thus, the app draws them after the layout.</summary>
    private void ScheduleRedraw()
    {
        if (_redrawQueued) return;
        _redrawQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _redrawQueued = false;
            DrawJoins();
        });
    }

    private void DrawJoins() => _joinLines.Draw(_block, _boxes);

    // ───────────────────────────── joins ─────────────────────────────

    /// <summary>The user dropped a column on a column of a different source. Add a condition to their join (or start a join).</summary>
    private void LinkColumns(ColumnRef dragged, ColumnRef target)
    {
        if (!_block.CanJoin(dragged.Table, target.Table))
        {
            if (!ThemedDialog.Confirm(Window.GetWindow(this), DialogKind.Question, "An APPLY has no ON",
                    $"Add {target} = {dragged} as a filter (WHERE) instead?", "Add filter")) return;
            _block.Filters.Add(new ColumnCondition { Left = target, RightColumn = dragged });
            _block.NotifyChanged();
            return;
        }

        var existing = _block.JoinBetween(dragged.Table, target.Table);
        // An APPLY has no ON clause. Thus, the other source is the one that gets the join.
        var (first, second) = target.Table.Apply == ApplyKind.None ? (dragged.Table, target.Table) : (target.Table, dragged.Table);
        var draft = existing?.Clone() ?? new Join { First = first, Second = second };
        draft.Conditions.Add(new ColumnCondition { Left = target, RightColumn = dragged });
        ShowJoinDialog(draft, existing);
    }

    private void EditJoin(Join join) => ShowJoinDialog(join.Clone(), join);

    private void ShowJoinDialog(Join draft, Join? existing)
    {
        var block = _block;
        switch (JoinDialog.Show(Window.GetWindow(this), _query, draft, canRemove: existing != null))
        {
            case JoinDialogResult.Apply:
                block.SetJoin(draft);
                break;
            case JoinDialogResult.Remove when existing != null:
                block.RemoveJoin(existing);
                break;
        }
    }

    private void RenameAlias(BuilderTable table)
    {
        var alias = ThemedDialog.AskText(Window.GetWindow(this), "Rename alias",
            $"Short name for {table.DisplayName} in the query.", table.Alias);
        if (alias == null) return;
        var old = table.Alias;
        if (!_block.RenameAlias(table, alias))
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Warning, "Alias not changed",
                "The alias can't be empty or the same as another source's.");
            return;
        }
        if (!string.Equals(table.Alias, old, StringComparison.OrdinalIgnoreCase) &&
            AliasUse.InSubselects(_query, _block, old) is { Count: > 0 } users)
            _notice = $"{string.Join(", ", users)} still use{(users.Count == 1 ? "s" : "")} the old alias {old}. Change it there.";
    }

    // ───────────────────────────── drag sources onto the canvas ─────────────────────────────

    private static ExplorerNode? DraggedTable(DragEventArgs e) =>
        e.Data.GetDataPresent(typeof(ExplorerNode)) && e.Data.GetData(typeof(ExplorerNode)) is ExplorerNode
        {
            Kind: NodeKind.Table or NodeKind.View
        } node ? node : null;

    private static QueryBlock? DraggedCte(DragEventArgs e) =>
        e.Data.GetDataPresent(typeof(QueryBlock)) ? e.Data.GetData(typeof(QueryBlock)) as QueryBlock : null;

    private void Surface_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(ColumnRef))) return; // a column drag: the boxes handle it
        e.Effects = DraggedTable(e) != null || (DraggedCte(e) is { } cte && _query.CtesUsableIn(_block).Contains(cte))
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Surface_Drop(object sender, DragEventArgs e)
    {
        var at = e.GetPosition(Surface);
        var spot = new Point(Math.Max(0, at.X - 40), Math.Max(0, at.Y - 15));

        if (DraggedCte(e) is { } cte)
        {
            e.Handled = true;
            if (_query.CtesUsableIn(_block).Contains(cte)) _block.AddSource(cte, spot.X, spot.Y);
            else
                ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, "Can't use this CTE here",
                    "A CTE can only read from CTEs listed before it in the strip.");
            return;
        }

        if (DraggedTable(e) is not { } node) return;
        e.Handled = true;
        if (node.Session != Session)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, "Different server",
                $"This Visual Query works on {Session.Server}. Open a new Visual Query for {node.Session.Server}.");
            return;
        }
        await AddTableAsync(node, spot);
    }

    /// <summary>
    /// While the user edits a SELECT that is kept as written, its column list follows the text (half a second after
    /// the typing stops). Thus, the boxes, strip and flow of the blocks that use it stay correct.
    /// </summary>
    private void UpdateRawColumns()
    {
        if (!_block.IsRaw || SqlImport.ColumnNamesOf(_block.RawSql!) is not { } columns) return;
        var before = _block.RawColumns?.Select(c => c.Name) ?? Array.Empty<string>();
        if (before.SequenceEqual(columns.Select(c => c.Name), StringComparer.Ordinal)) return;
        _block.RawColumns = columns;
        _query.NotifyChanged();
    }

    private async void RawRebuild_Click(object sender, RoutedEventArgs e)
    {
        var block = _block;
        var owner = Window.GetWindow(this);
        IReadOnlyList<string> notes;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var database = _query.Database ?? Session.Profile.Database ?? "master";
            notes = await SqlImport.RebuildAsync(_query, block, database, BuilderCatalog.ColumnsOf(Session));
        }
        catch (ImportException ex)
        {
            ThemedDialog.Notify(owner, DialogKind.Warning, "Can't open this on the canvas", ex.Message);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        _query.NotifyChanged();
        if (block.IsRaw)
            ThemedDialog.Notify(owner, DialogKind.Info, "Still kept as written",
                $"{_query.Label(block)} still can't be shown on the canvas, because {block.RawReason}.");
        else if (notes.Count > 0)
            ThemedDialog.Notify(owner, DialogKind.Info, "Opened on the canvas",
                "These parts are kept as written:\n\n" + string.Join("\n", notes.Select(n => "• " + n)));
    }

    private void RawToVisual_Click(object sender, RoutedEventArgs e)
    {
        if (!ThemedDialog.Confirm(Window.GetWindow(this), DialogKind.Question, $"Build {_query.Label(_block)} visually?",
                "The SQL kept as written is cleared, and you build this SELECT on the canvas from scratch. " +
                "Copy it first if you want to keep it.", "Clear and build", "Keep the SQL"))
            return;
        _block.RawSql = null;
        _block.RawReason = null;
        _block.RawColumns = null;
        _block.ColumnList = null; // the names belong to the SQL that the user clears
        _query.NotifyChanged();
    }

    // ───────────────────────────── SQL actions ─────────────────────────────

    private void CopySql_Click(object sender, RoutedEventArgs e) => ClipboardText.Copy(UserSql());

    private void Preview_Click(object sender, RoutedEventArgs e) => _ = RunHereAsync(UserSql(), RunMode.Preview);
    private async void ExecuteButton_Run(object? sender, RunMode mode) => await ExecuteAsync(mode);

    private void OpenInQuery_Click(object sender, RoutedEventArgs e)
    {
        if (!_query.IsEmpty) QueryRequested?.Invoke(this, new QueryRequest(UserSql(), _query.Database));
    }

    /// <summary>The SQL as the builder gives it: signed, with the layout line, but not if Settings turns it off.</summary>
    private string UserSql() =>
        SqlGenerator.Generate(_query, signed: true, layout: App.Settings.BuilderLayoutComment);

    // ───────────────────────────── running here ─────────────────────────────

    /// <summary>Runs the full query (F5 / ▶ Execute). The results show below the SQL.</summary>
    public Task ExecuteAsync(RunMode mode = RunMode.Normal) => RunHereAsync(UserSql(), mode);


    /// <summary>The Database dropdown: the query moves to that database (and runs there).</summary>
    public Task ChangeDatabaseAsync(string database)
    {
        if (!Results.IsRunning && !string.Equals(database, _query.Database, StringComparison.OrdinalIgnoreCase)) _query.MoveTo(database);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Runs in the database of the query (the database of the first table). Thus, the SQL has the meaning that the
    /// canvas shows.
    /// </summary>
    private Task RunHereAsync(string sql, RunMode mode = RunMode.Normal) =>
        _query.IsEmpty ? Task.CompletedTask : Results.RunAsync(sql, database: _query.Database, mode: mode);

    // ───────────────────────────── panes ─────────────────────────────

    private FoldingPane _sqlPane = null!;

    private void SetUpPanes()
    {
        _sqlPane = new FoldingPane(SqlRow, CanvasRow, (FrameworkElement)SqlView.Parent, SqlView, SqlChevron, SqlGrip, 240);
        ResultsArea.Attach(ResultsRow, CanvasRow, 280, hiddenUntilFirstRun: true);
    }

    private void SqlHeading_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => _sqlPane.Toggle();

    /// <summary>Ctrl+R: fold or unfold the results (if there are results).</summary>
    public void ToggleResults() => ResultsArea.Toggle();

    // The right panel folds to a thin strip at the edge of the window.
    private void FoldSidePanel(bool folded)
    {
        RightPanel.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        SidePanelStrip.Visibility = folded ? Visibility.Visible : Visibility.Collapsed;
        SidePanelStripText.Text = RightPanel.ModeName.ToUpperInvariant();
        SidePanelHost.Width = folded ? 30 : 330;
    }

    private void SidePanelStrip_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => FoldSidePanel(false);

    /// <summary>The line of an error, in the SQL below the canvas.</summary>
    private void GoToSqlLine(int line)
    {
        line = Math.Clamp(line, 1, SqlView.Document.LineCount);
        SqlView.TextArea.Caret.Line = line;
        SqlView.TextArea.Caret.Column = 1;
        SqlView.ScrollToLine(line);
        SqlView.Focus();
    }

    // ───────────────────────────── saving ─────────────────────────────

    private string? _filePath;

    /// <summary>Saves the SQL of the builder (with its Created-with and layout lines) to a .sql file.</summary>
    public bool Save(bool saveAs)
    {
        var owner = Window.GetWindow(this);
        if (_query.IsEmpty)
        {
            ThemedDialog.Notify(owner, DialogKind.Info, "Nothing to save yet", "Add tables first.");
            return false;
        }

        if (SqlFile.Save(this, _filePath, _title, UserSql(), saveAs) is not { } path) return false;
        _filePath = path;
        return true;
    }

    // ───────────────────────────── tab ─────────────────────────────

    public bool ConfirmClose()
    {
        var owner = Window.GetWindow(this);
        if (Results.IsRunning &&
            !ThemedDialog.Confirm(owner, DialogKind.Warning, $"{_title} is still running",
                "Closing it cancels the query.", "Cancel query and close", "Keep running"))
            return false;
        return _query.IsEmpty ||
               ThemedDialog.ConfirmKeeping(owner, DialogKind.Question, $"Close {_title}?",
                   "The diagram isn't saved. Use “Open in new query” first if you want to keep the SQL.", "Close", "Keep open");
    }



    public void Dispose()
    {
        _events.Dispose();
        Results.Dispose();
    }
}
