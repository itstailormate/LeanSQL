using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LeanSQL.Builder;
using Condition = LeanSQL.Builder.Condition; // not System.Windows.Condition

namespace LeanSQL.Views.Builder;

/// <summary>
/// The builder's right panel for the selected block. Customizing: output columns, WHERE, HAVING and
/// ORDER BY, in sections that can be hidden. Formatting: the formatting steps of each output column.
/// Rebuilt from the model on every structural change; edits inside a row only raise
/// <see cref="SqlChanged"/>, so a row is never rebuilt while one of its controls is in use.
/// </summary>
public partial class SidePanel : UserControl
{
    /// <summary>A section with more items than this starts hidden when its block is opened.</summary>
    private const int AutoCollapseOver = 5;

    private Query _query = new();
    private QueryBlock? _block;

    /// <summary>Sections the user hid or showed, per block; the others follow the item count.</summary>
    private readonly Dictionary<QueryBlock, Dictionary<string, bool>> _chosen = new();

    /// <summary>Whether each section is hidden right now (decided when a block is opened, then by the user).</summary>
    private readonly Dictionary<string, bool> _collapsed = new();

    private readonly ObservableCollection<string> _collations = new(Formatting.Collations);
    private bool _collationsLoaded;

    public SidePanel() => InitializeComponent();

    /// <summary>An edit inside a row: only the SQL changes.</summary>
    public event EventHandler? SqlChanged;

    /// <summary>"Open subselect" on a filter.</summary>
    public event EventHandler<QueryBlock>? OpenRequested;

    /// <summary>The server's collations for COLLATE steps, read the first time the Formatting view is shown.</summary>
    public Func<Task<IReadOnlyList<string>>>? CollationSource { get; set; }

    /// <summary>The fold button: the host folds the panel to a strip.</summary>
    public event EventHandler? FoldRequested;

    /// <summary>"Customizing" or "Formatting", for the folded strip.</summary>
    public string ModeName => FormattingMode.IsChecked == true ? "Formatting" : "Customizing";

    private void Fold_Click(object sender, RoutedEventArgs e) => FoldRequested?.Invoke(this, EventArgs.Empty);

    private void RaiseSqlChanged() => SqlChanged?.Invoke(this, EventArgs.Empty);

    // ───────────────────────────── rendering ─────────────────────────────

    public void Render(Query query, QueryBlock block)
    {
        var opened = block != _block;
        _query = query;
        _block = block;

        var counts = new Dictionary<string, int>
        {
            ["outputs"] = block.Outputs.Count,
            ["filters"] = block.Filters.Count,
            ["having"] = block.GroupFilters.Count,
            ["sort"] = query.OrderBy.Count
        };
        if (opened)
        {
            var chosen = _chosen.GetValueOrDefault(block);
            foreach (var (key, count) in counts)
                _collapsed[key] = chosen != null && chosen.TryGetValue(key, out var hidden) ? hidden : count > AutoCollapseOver;
        }

        RenderOutputs(block);
        RenderConditions(block);
        RenderSort(block);
        RenderFormatting(block);

        OutputsTitle.Text = $"OUTPUT COLUMNS ({counts["outputs"]})";
        FiltersTitle.Text = Titled("FILTERS (WHERE)", counts["filters"]);
        HavingTitle.Text = Titled("GROUP FILTERS (HAVING)", counts["having"]);
        SortTitle.Text = Titled(query.Parts.Count > 1 ? "SORT (ORDER BY) · WHOLE RESULT" : "SORT (ORDER BY)", counts["sort"]);
        ApplySections();
    }

    private static string Titled(string title, int count) => count > 0 ? $"{title} ({count})" : title;

    private void RenderOutputs(QueryBlock block)
    {
        var grouped = block.IsGrouped;
        OutputsList.ItemsSource = block.Outputs.Select(o => new OutputRow(o, grouped, RaiseSqlChanged, _query.NotifyChanged)).ToList();
        NoOutputs.Visibility = block.Outputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AddCaseButton.IsEnabled = block.Tables.Count > 0;
    }

    private void RenderConditions(QueryBlock block)
    {
        var tables = block.Tables.ToList();
        FiltersList.ItemsSource = block.Filters.Select(f => new FilterRow(f, tables, RaiseSqlChanged, () => _query.NewSubquery(block))).ToList();
        HavingList.ItemsSource = block.GroupFilters.Select(h => new HavingRow(h, tables, RaiseSqlChanged)).ToList();
        AddFilterButton.IsEnabled = AddHavingButton.IsEnabled = AddSqlFilterButton.IsEnabled = AddSqlHavingButton.IsEnabled = block.Tables.Count > 0;
    }

    /// <summary>ORDER BY belongs to the result, so it's edited from a part of it.</summary>
    private void RenderSort(QueryBlock block)
    {
        var onResult = block.Role == BlockRole.Part;
        SortSection.Visibility = onResult ? Visibility.Visible : Visibility.Collapsed;
        SortHint.Text = !onResult
            ? "Sorting applies to the whole result: open the main query (or a part) to set it."
            : _query.Parts.Count > 1
                ? "With UNION, sorting applies to the combined result, by the names of Part 1's columns. TOP and DISTINCT stay per part."
                : _query.AllowsColumnSort
                    ? "Sort by an output column, or by any column of the sources."
                    : "Sort by an output column (grouped or DISTINCT queries can only sort by what they return).";

        var choices = SortChoices();
        SortList.ItemsSource = _query.OrderBy.Select(s => new SortRow(s, choices, RaiseSqlChanged)).ToList();
        AddSortButton.IsEnabled = choices.Count > 0;

        SuffixPanel.Visibility = _query.Suffix.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SuffixBox.Text != _query.Suffix) SuffixBox.Text = _query.Suffix;
    }

    private void RenderFormatting(QueryBlock block)
    {
        var names = block.OutputNames();
        FormatList.ItemsSource = block.Outputs
            .Select((o, i) => new FormatColumnRow(_query, o, names[i], _collations, RaiseSqlChanged)).ToList();
        NoFormatColumns.Visibility = block.Outputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var formatted = block.Outputs.Count(o => o.Steps.Count > 0);
        FormatTitle.Text = formatted > 0 ? $"FORMATTING ({formatted} of {block.Outputs.Count} columns)" : "FORMATTING";
    }

    // ───────────────────────────── sections ─────────────────────────────

    private (FrameworkElement Body, FrameworkElement Chevron) Section(string key) => key switch
    {
        "outputs" => (OutputsBody, OutputsChevron),
        "filters" => (FiltersBody, FiltersChevron),
        "having" => (HavingBody, HavingChevron),
        _ => (SortBody, SortChevron)
    };

    private void ApplySections()
    {
        foreach (var (key, hidden) in _collapsed)
        {
            var (body, chevron) = Section(key);
            body.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            chevron.RenderTransform = new RotateTransform(hidden ? -90 : 0);
        }
    }

    private void SectionHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (_block == null || (sender as FrameworkElement)?.Tag is not string key) return;
        var hidden = !_collapsed.GetValueOrDefault(key);
        _collapsed[key] = hidden;
        if (!_chosen.TryGetValue(_block, out var chosen)) _chosen[_block] = chosen = new Dictionary<string, bool>();
        chosen[key] = hidden;
        ApplySections();
    }

    private async void PanelMode_Checked(object sender, RoutedEventArgs e)
    {
        if (CustomizingView == null || FormattingView == null) return; // during InitializeComponent
        var formatting = FormattingMode.IsChecked == true;
        CustomizingView.Visibility = formatting ? Visibility.Collapsed : Visibility.Visible;
        FormattingView.Visibility = formatting ? Visibility.Visible : Visibility.Collapsed;
        if (formatting) await LoadCollationsAsync();
    }

    private async Task LoadCollationsAsync()
    {
        if (_collationsLoaded || CollationSource == null) return;
        _collationsLoaded = true;
        try
        {
            var names = await CollationSource();
            if (names.Count == 0) return;
            _collations.Clear();
            foreach (var name in names) _collations.Add(name);
        }
        catch (Exception)
        {
            // No permission or no connection: the common collations stay, and any name can be typed.
        }
    }

    // ───────────────────────────── output columns ─────────────────────────────

    private QueryBlock Block => _block ?? throw new InvalidOperationException("The panel shows no block yet.");

    private static T? RowOf<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void MoveOutput(object sender, int by)
    {
        if (RowOf<OutputRow>(sender)?.Model is not { } output) return;
        var outputs = Block.Outputs;
        var i = outputs.IndexOf(output);
        var j = i + by;
        if (i < 0 || j < 0 || j >= outputs.Count) return;
        (outputs[i], outputs[j]) = (outputs[j], outputs[i]);
        Block.NotifyChanged();
    }

    private void OutputUp_Click(object sender, RoutedEventArgs e) => MoveOutput(sender, -1);
    private void OutputDown_Click(object sender, RoutedEventArgs e) => MoveOutput(sender, +1);

    private void OutputRemove_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf<OutputRow>(sender)?.Model is not { } output) return;
        Block.Outputs.Remove(output);
        Block.NotifyChanged();
    }

    private void AddCalculated_Click(object sender, RoutedEventArgs e)
    {
        Block.Outputs.Add(new OutputColumn { Expression = "" });
        Block.NotifyChanged();
    }

    private void AddCase_Click(object sender, RoutedEventArgs e)
    {
        if (CaseDialog.NewCondition(Block) is not { } condition) return;
        var draft = new CaseExpression { Legs = { new CaseLeg { When = { condition } } } };
        string? alias = null;
        if (CaseDialog.Show(Window.GetWindow(this), _query, Block, draft, ref alias, canRemove: false) != CaseDialogResult.Apply) return;
        Block.Outputs.Add(new OutputColumn { Case = draft, Alias = alias });
        Block.NotifyChanged();
    }

    private void OutputEditCase_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf<OutputRow>(sender)?.Model is not { Case: { } existing } output) return;
        var draft = existing.Clone();
        var alias = output.Alias;
        switch (CaseDialog.Show(Window.GetWindow(this), _query, Block, draft, ref alias, canRemove: true))
        {
            case CaseDialogResult.Apply:
                output.Case = draft;
                output.Alias = alias;
                break;
            case CaseDialogResult.Remove:
                Block.Outputs.Remove(output);
                break;
            default:
                return;
        }
        Block.NotifyChanged();
    }

    // ───────────────────────────── WHERE / HAVING ─────────────────────────────

    private void AddFilter_Click(object sender, RoutedEventArgs e)
    {
        if (Block.AllColumns().FirstOrDefault() is not { } first) return;
        Block.Filters.Add(new Condition { Left = first, Op = CompareOp.Equal });
        Block.NotifyChanged();
    }

    /// <summary>A condition typed as SQL, used as it is (1 = 1, YEAR(x) = 2026, a OR b …).</summary>
    private void AddSqlFilter_Click(object sender, RoutedEventArgs e) => AddSqlCondition(Block.Filters);
    private void AddSqlHaving_Click(object sender, RoutedEventArgs e) => AddSqlCondition(Block.GroupFilters);

    private void AddSqlCondition(List<Condition> list)
    {
        // Left is required by the model but unused for SQL conditions (as for ones kept from imported SQL).
        if (Block.AllColumns().FirstOrDefault() is not { } any) return;
        list.Add(new Condition { Left = any, Raw = "1 = 1" });
        Block.NotifyChanged();
    }

    private void FilterRemove_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf<FilterRow>(sender) is not { } row) return;
        Block.Filters.Remove(row.Model);
        Block.NotifyChanged();
    }

    private void FilterOpenSubquery_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf<FilterRow>(sender)?.Model.Subquery is { } sub) OpenRequested?.Invoke(this, sub);
    }

    private void AddHaving_Click(object sender, RoutedEventArgs e)
    {
        if (Block.AllColumns().FirstOrDefault() is not { } first) return;
        Block.GroupFilters.Add(new Condition { Left = first, Agg = Aggregate.Count, Op = CompareOp.Greater });
        Block.NotifyChanged();
    }

    private void HavingRemove_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf<HavingRow>(sender) is not { } row) return;
        Block.GroupFilters.Remove(row.Model);
        Block.NotifyChanged();
    }

    // ───────────────────────────── ORDER BY ─────────────────────────────

    private List<SortTarget> SortChoices()
    {
        var first = _query.Parts[0];
        var names = first.OutputNames();
        var choices = first.Outputs.Select((o, i) => new SortTarget(names[i], o, null)).ToList();
        if (_query.AllowsColumnSort)
            choices.AddRange(first.AllColumns().Select(c => new SortTarget(c.ToString(), null, c)));
        return choices;
    }

    private void AddSort_Click(object sender, RoutedEventArgs e)
    {
        if (SortChoices().FirstOrDefault() is not { } first) return;
        _query.OrderBy.Add(new SortItem { Output = first.Output, Column = first.Column });
        _query.NotifyChanged();
    }

    private void SortRemove_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf<SortRow>(sender) is not { } row) return;
        _query.OrderBy.Remove(row.Model);
        _query.NotifyChanged();
    }

    private void SortDirection_Click(object sender, RoutedEventArgs e) => RowOf<SortRow>(sender)?.ToggleDirection();

    private void Suffix_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SuffixBox.Text == _query.Suffix) return;
        _query.Suffix = SuffixBox.Text;
        RaiseSqlChanged();
    }

    // ───────────────────────────── formatting ─────────────────────────────

    private static readonly (FormatKind Kind, string Text)[] StepMenu =
    {
        (FormatKind.Convert, "CONVERT · type, with a style"),
        (FormatKind.TryConvert, "TRY_CONVERT · NULL when it can't"),
        (FormatKind.Cast, "CAST · type"),
        (FormatKind.TryCast, "TRY_CAST · NULL when it can't"),
        (FormatKind.Coalesce, "COALESCE · fallback for NULL"),
        (FormatKind.Time, "Time · YEAR, EOMONTH, SOWEEK, …"),
        (FormatKind.Collate, "COLLATE · compare and sort rules")
    };

    private void AddStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || RowOf<FormatColumnRow>(sender)?.Model is not { } output) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (kind, text) in StepMenu)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) =>
            {
                output.Steps.Add(NewStep(kind, output));
                _query.NotifyChanged(); // the canvas shows ƒ and the step list grows
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>A new step with defaults that fit the column: 0 as the fallback of a number, the server's collation.</summary>
    private FormatStep NewStep(FormatKind kind, OutputColumn output)
    {
        var type = output.Ref is { } r ? r.Table.Column(r.Column)?.Type : null;
        var numeric = output.Steps.Count == 0 && type != null && SqlGenerator.IsNumericType(type);
        return new FormatStep
        {
            Kind = kind,
            Type = kind is FormatKind.Cast or FormatKind.TryCast ? "date" : "nvarchar(50)",
            Fallbacks = numeric ? "0" : "",
            Unit = TimeUnit.Year,
            Collation = _collations.FirstOrDefault() ?? "Latin1_General_CI_AS"
        };
    }

    private OutputColumn? OwnerOf(FormatStep step) => Block.Outputs.FirstOrDefault(o => o.Steps.Contains(step));

    private void MoveStep(object sender, int by)
    {
        if (RowOf<FormatStepRow>(sender)?.Model is not { } step || OwnerOf(step) is not { } output) return;
        var i = output.Steps.IndexOf(step);
        var j = i + by;
        if (j < 0 || j >= output.Steps.Count) return;
        (output.Steps[i], output.Steps[j]) = (output.Steps[j], output.Steps[i]);
        _query.NotifyChanged();
    }

    private void StepUp_Click(object sender, RoutedEventArgs e) => MoveStep(sender, -1);
    private void StepDown_Click(object sender, RoutedEventArgs e) => MoveStep(sender, +1);

    private void StepRemove_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf<FormatStepRow>(sender)?.Model is not { } step || OwnerOf(step) is not { } output) return;
        output.Steps.Remove(step);
        _query.NotifyChanged();
    }
}
