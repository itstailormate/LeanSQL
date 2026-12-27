using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LeanSQL.Builder;
using LeanSQL.Builder.Merge;
using LeanSQL.Services;

namespace LeanSQL.Views.Builder;

/// <summary>The merged query, and the tab that gets it.</summary>
/// <param name="Target">Null for a new Visual Query.</param>
/// <param name="CloseSource">Close the tab of the added query.</param>
public sealed record UseInQueryResult(QueryBuilderTab Source, QueryBuilderTab? Target, MergeResult Merged, string Name, bool CloseSource);

/// <summary>
/// "Use in another query" and "+ From another query": which query goes where, how it takes part there, and what changes. The rules are in
/// <see cref="QueryMerge"/>. This window only shows the selections. Until the user clicks Add, no query changes.
/// </summary>
public partial class UseInQueryWindow : Window
{
    private static readonly IReadOnlyList<MergeNote> NothingElse = new[] { new MergeNote("Nothing else changes.") };

    private readonly QueryBuilderTab _tab; // the tab where the user started
    private readonly bool _bringIn;        // true: the other query comes into this tab. False: this query goes to the other one.
    private readonly Subscriptions _events = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly ObservableCollection<PairRow> _pairs = new();
    private IReadOnlyList<ShowRow> _shown = Array.Empty<ShowRow>();
    private QueryMerge? _merge; // null if the two queries cannot be combined
    private MergeResult? _merged;
    private bool _nameTyped; // the user changed the suggested name, thus it stays when the target changes
    private bool _paused;    // the window fills its boxes: write the SQL one time, after them

    public UseInQueryWindow(QueryBuilderTab tab, IReadOnlyList<QueryBuilderTab> others, bool bringIn)
    {
        _paused = true; // the boxes raise their events during InitializeComponent
        InitializeComponent();
        Theme.Attach(this);
        (_tab, _bringIn) = (tab, bringIn);
        var here = tab.Query.IsEmpty ? tab.Title : $"{tab.Title} ({tab.Database})";
        Title = bringIn ? $"Add another query to {here}" : $"Use {here} in another query";
        WhereHeading.Text = bringIn ? "1 · ADD THIS QUERY" : "1 · ADD IT TO";
        BlockText.Text = bringIn ? "To the part" : "In its part";
        SqlEditor.Configure(SqlView);
        _events.OnThemeChanged((_, _) => SqlEditor.ApplyTheme(SqlView));
        _timer.Tick += (_, _) => WriteSql();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _events.Dispose();
        };

        PairList.ItemsSource = _pairs;
        var queries = others.Select(ListedQuery.Of).ToList();
        if (!bringIn) queries.Add(ListedQuery.New());
        TabList.ItemsSource = queries;
        _paused = false;
        TabList.SelectedIndex = 0; // Tab_Changed fills all other boxes
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <summary>Set after Add.</summary>
    public UseInQueryResult? Result { get; private set; }

    private QueryBlock? SelectedBlock => (BlockList.SelectedItem as TargetBlock)?.Block;

    // ───────────────────────────── where to ─────────────────────────────

    private void Tab_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_paused || TabList.SelectedItem is not ListedQuery other) return;
        _paused = true;
        var here = ListedQuery.Of(_tab);
        var (source, target) = _bringIn ? (other, here) : (here, other);
        Choices.IsEnabled = BlockList.IsEnabled = QueryMerge.TryPrepare(source.Query, source.Title, target.Query, target.Title,
            _tab.Session.ReadsOtherDatabases, out _merge, out var whyNot);
        ReasonText.Text = whyNot ?? "";
        ReasonText.Visibility = Show(whyNot != null);
        SqlHeading.Text = $"SQL OF {target.Title.ToUpperInvariant()}, AFTER ADDING";
        AddButton.Content = new TextBlock { Text = $"Add to {target.Title}" }; // a plain text can lose an underscore
        CloseText.Text = $"Close {source.Title} after adding";
        (UnionTarget.Text, UnionSource.Text) = (target.Title, source.Title);
        CloseBox.IsEnabled = !source.Tab!.Results.IsRunning;
        CloseBox.ToolTip = source.Tab.Results.IsRunning ? "It is still running." : "“Take it out” opens it again.";
        if (source.Tab.Results.IsRunning) CloseBox.IsChecked = false;

        var blocks = QueryMerge.TargetsIn(target.Query).Select(b => new TargetBlock(b, target.Query.Label(b))).ToList();
        BlockList.ItemsSource = blocks;
        BlockList.SelectedItem = blocks.FirstOrDefault(b => b.Block == target.Tab?.OpenBlock) ?? blocks.FirstOrDefault();
        if (!_nameTyped && _merge != null) NameBox.Text = _merge.SuggestedName();
        FillBlock();
        _paused = false;
        WriteSql();
    }

    private void Block_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_paused) return;
        _paused = true;
        FillBlock();
        _paused = false;
        WriteSql();
    }

    /// <summary>The possible uses for the selected block, and what each of them suggests.</summary>
    private void FillBlock()
    {
        _pairs.Clear();
        ShowList.ItemsSource = _shown = Array.Empty<ShowRow>();
        FilterTarget.ItemsSource = FilterColumn.ItemsSource = UnionList.ItemsSource = null;
        if (_merge is { } merge && SelectedBlock is { } block)
        {
            Allow(AsFilter, merge.Filter.WhyNot(block));
            Allow(AsUnion, merge.Union.WhyNot(block));
            FillSource(merge.Cte, block); // the same for a subselect
            FillFilter(merge.Filter, block);
            UnionList.ItemsSource = merge.Union.Columns();
        }
        ShowUse();
    }

    /// <summary>A use that is not possible stays visible, and its tooltip tells why. A CTE is always possible.</summary>
    private void Allow(RadioButton use, string? whyNot)
    {
        use.IsEnabled = whyNot == null;
        use.ToolTip = whyNot;
        if (whyNot != null && use.IsChecked == true) AsCte.IsChecked = true;
    }

    private void FillSource(SourceUse use, QueryBlock block)
    {
        var pairs = use.SuggestedPairs(block);
        foreach (var pair in pairs) _pairs.Add(PairRow.Of(pair, ColumnNames, TargetColumns(block), Changed));
        AddPairButton.IsEnabled = ColumnNames.Count > 0;

        var tick = use.FixedColumns(block) == null;
        ShowList.ItemsSource = _shown = _merge!.Columns
            .Select(c => new ShowRow(c.Name, c.Type, Changed) { Show = tick && pairs.All(p => p.Column != c.Name) }).ToList();
        NoColumnsText.Visibility = Show(_shown.Count == 0);
    }

    private void FillFilter(FilterUse use, QueryBlock block)
    {
        var suggested = use.SuggestedPair(block);
        FilterTarget.ItemsSource = TargetColumns(block);
        FilterTarget.SelectedItem = suggested?.Target;
        FilterColumn.ItemsSource = ColumnNames;
        FilterColumn.SelectedItem = suggested?.Column ?? (ColumnNames.Count == 1 ? ColumnNames[0] : null);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private IReadOnlyList<string> ColumnNames => _merge!.Columns.Select(c => c.Name).ToList();

    private static IReadOnlyList<ColumnRef> TargetColumns(QueryBlock block) => block.AllColumns().ToList();

    // ───────────────────────────── the choices ─────────────────────────────

    private void Name_Changed(object sender, TextChangedEventArgs e)
    {
        if (_paused) return;
        _nameTyped = true;
        Changed();
    }

    private void Kind_Checked(object sender, RoutedEventArgs e)
    {
        if (_paused) return;
        ShowUse();
        Changed();
    }

    /// <summary>The selected use. Null if the two queries cannot be combined.</summary>
    private MergeUse? Use =>
        AsSubselect.IsChecked == true ? _merge?.Subselect
        : AsFilter.IsChecked == true ? _merge?.Filter
        : AsUnion.IsChecked == true ? _merge?.Union
        : _merge?.Cte;

    /// <summary>The help for the selected use, and the boxes that it needs.</summary>
    private void ShowUse()
    {
        var use = Use;
        KindHelp.Text = use == null ? "" : $"{use.Help} It is a copy, so later changes in the original don't follow.";
        NamePanel.Visibility = Show(use is { NeedsName: true });
        JoinPanel.Visibility = Show(use is SourceUse && SelectedBlock is { Tables.Count: > 0 });
        ShowPanel.Visibility = Show(use is SourceUse);
        FilterPanel.Visibility = Show(use is FilterUse);
        UnionPanel.Visibility = Show(use is UnionUse);
        OperatorHelp.Text = (use as UnionUse)?.Meaning(Operator) ?? "";
    }

    private SetOperator Operator =>
        OpUnion.IsChecked == true ? SetOperator.Union
        : OpExcept.IsChecked == true ? SetOperator.Except
        : OpIntersect.IsChecked == true ? SetOperator.Intersect
        : SetOperator.UnionAll;

    private void Operator_Checked(object sender, RoutedEventArgs e)
    {
        if (_paused) return;
        ShowUse();
        Changed();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => Changed();

    /// <summary>The two columns that the filter compares. Null if the user did not select both.</summary>
    private JoinPair? FilterPair =>
        FilterColumn.SelectedItem is string column && FilterTarget.SelectedItem is ColumnRef target ? new JoinPair(column, target) : null;

    private void Join_Checked(object sender, RoutedEventArgs e) => Changed();

    private void AddPair_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedBlock is { } block) _pairs.Add(new PairRow(ColumnNames, TargetColumns(block), Changed));
    }

    private void RemovePair_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PairRow row) return;
        _pairs.Remove(row);
        Changed();
    }

    private void TickAll_Click(object sender, RoutedEventArgs e) => ShowAll(true);
    private void ClearShown_Click(object sender, RoutedEventArgs e) => ShowAll(false);

    private void ShowAll(bool show)
    {
        foreach (var row in _shown) row.Show = show; // the timer writes the SQL one time for all of them
    }

    /// <summary>Writes the SQL a moment after the last change. Thus, the window stays fast while the user types.</summary>
    private void Changed()
    {
        if (_paused) return;
        _timer.Stop();
        _timer.Start();
    }

    // ───────────────────────────── the result ─────────────────────────────

    private void WriteSql()
    {
        _timer.Stop();
        _merged = null;
        var problem = Use is { NeedsName: true } ? _merge?.NameProblem(NameBox.Text) : null;
        NameProblem.Text = problem ?? "";
        NameProblem.Visibility = Show(problem != null);
        FilterProblem.Visibility = Show(FilterPair == null);

        if (problem == null && SelectedBlock is { } block) _merged = Merged(block);

        AddButton.IsEnabled = _merged != null;
        NoteList.ItemsSource = _merged == null ? null : _merged.Notes.Count > 0 ? _merged.Notes : NothingElse;
        var offset = SqlView.VerticalOffset;
        SqlView.Text = _merged == null ? "" : SqlGenerator.Generate(_merged.Query);
        SqlView.ScrollToVerticalOffset(offset);
    }

    /// <summary>The merged query for the selected use. Null if the user did not select all that it needs.</summary>
    private MergeResult? Merged(QueryBlock block) => Use switch
    {
        SourceUse use => use.Apply(new SourceChoices(block, NameBox.Text, InnerJoin.IsChecked == true ? JoinKind.Inner : JoinKind.Left,
            _pairs.Select(p => p.Pair).OfType<JoinPair>().ToList(), _shown.Where(s => s.Show).Select(s => s.Name).ToList())),
        FilterUse use when FilterPair is { } pair => use.Apply(new FilterChoices(block, NameBox.Text, pair, IsNotInList.IsChecked == true)),
        UnionUse use => use.Apply(NameBox.Text, Operator),
        _ => null
    };

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        WriteSql(); // the last change can still wait for the timer
        if (_merged == null || TabList.SelectedItem is not ListedQuery other) return;
        var (source, target) = _bringIn ? (other.Tab!, _tab) : (_tab, other.Tab);
        var name = Use is { NeedsName: true } ? NameBox.Text.Trim() : source.Title;
        Result = new UseInQueryResult(source, target, _merged, name, CloseBox.IsChecked == true);
        DialogResult = true;
    }
}
