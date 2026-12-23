using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LeanSQL.Builder;
using LeanSQL.Builder.Merge;
using LeanSQL.Services;

namespace LeanSQL.Views.Builder;

/// <summary>The merged query for one of the open tabs.</summary>
public sealed record UseInQueryResult(QueryBuilderTab Tab, MergeResult Merged, string Name);

/// <summary>
/// "Use in another query": where the query goes, how it joins, and what changes. The rules are in <see cref="QueryMerge"/>. This window
/// only shows the selections. Until the user clicks Add, no query changes.
/// </summary>
public partial class UseInQueryWindow : Window
{
    private static readonly IReadOnlyList<MergeNote> NothingElse = new[] { new MergeNote("Nothing else changes.") };

    private readonly QueryBuilderTab _source;
    private readonly Subscriptions _events = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly ObservableCollection<PairRow> _pairs = new();
    private IReadOnlyList<ShowRow> _shown = Array.Empty<ShowRow>();
    private QueryMerge? _merge;
    private MergeResult? _merged;
    private bool _nameTyped; // the user changed the suggested name, thus it stays when the target changes
    private bool _paused;    // the window fills its boxes: write the SQL one time, after them

    public UseInQueryWindow(QueryBuilderTab source, IReadOnlyList<QueryBuilderTab> others)
    {
        _paused = true; // the boxes raise their events during InitializeComponent
        InitializeComponent();
        Theme.Attach(this);
        _source = source;
        Title = $"Use {source.Title} in another query";
        SqlEditor.Configure(SqlView);
        _events.OnThemeChanged((_, _) => SqlEditor.ApplyTheme(SqlView));
        _timer.Tick += (_, _) => WriteSql();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _events.Dispose();
        };

        CloseText.Text = $"Close {source.Title} after adding"; // a TextBlock, because a plain text can lose an underscore
        CloseBox.IsEnabled = !source.IsRunning;
        CloseBox.ToolTip = source.IsRunning ? "It is still running." : "“Take it out” opens it again.";
        PairList.ItemsSource = _pairs;
        TabList.ItemsSource = others.Select(t => new TargetTab(t)).ToList();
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

    public bool CloseSource => CloseBox.IsChecked == true;

    private QueryBuilderTab? SelectedTab => (TabList.SelectedItem as TargetTab)?.Tab;
    private QueryBlock? SelectedBlock => (BlockList.SelectedItem as TargetBlock)?.Block;

    // ───────────────────────────── where to ─────────────────────────────

    private void Tab_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_paused || SelectedTab is not { } tab) return;
        _paused = true;
        _merge = new QueryMerge(_source.Query, _source.Title, tab.Query, tab.Title);
        ReasonText.Text = _merge.WhyNot ?? "";
        ReasonText.Visibility = _merge.WhyNot == null ? Visibility.Collapsed : Visibility.Visible;
        Choices.IsEnabled = BlockList.IsEnabled = _merge.WhyNot == null;
        SqlHeading.Text = $"SQL OF {tab.Title.ToUpperInvariant()}, AFTER ADDING";
        AddButton.Content = new TextBlock { Text = $"Add to {tab.Title}" };

        var blocks = _merge.Targets.Select(b => new TargetBlock(b, tab.Query.Label(b))).ToList();
        BlockList.ItemsSource = blocks;
        BlockList.SelectedItem = blocks.FirstOrDefault(b => b.Block == tab.OpenBlock) ?? blocks.FirstOrDefault();
        if (!_nameTyped) NameBox.Text = _merge.SuggestedName();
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

    /// <summary>The suggested join and columns for the selected block.</summary>
    private void FillBlock()
    {
        _pairs.Clear();
        if (_merge is not { WhyNot: null } merge || SelectedBlock is not { } block)
        {
            ShowList.ItemsSource = _shown = Array.Empty<ShowRow>();
            return;
        }
        var pairs = merge.SuggestedPairs(block);
        foreach (var pair in pairs) _pairs.Add(PairRow.Of(pair, ColumnNames, TargetColumns(block), Changed));
        JoinPanel.Visibility = block.Tables.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AddPairButton.IsEnabled = merge.Columns.Count > 0;

        var tick = merge.FixedColumns(block) == null;
        ShowList.ItemsSource = _shown = merge.Columns
            .Select(c => new ShowRow(c.Name, c.Type, Changed) { Show = tick && pairs.All(p => p.Column != c.Name) }).ToList();
        NoColumnsText.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private IReadOnlyList<string> ColumnNames => _merge!.Columns.Select(c => c.Name).ToList();

    private static IReadOnlyList<ColumnRef> TargetColumns(QueryBlock block) => block.AllColumns().ToList();

    // ───────────────────────────── the choices ─────────────────────────────

    private void Name_Changed(object sender, TextChangedEventArgs e)
    {
        if (_paused) return;
        _nameTyped = true;
        Changed();
    }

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
        var problem = _merge is { WhyNot: null } usable ? usable.NameProblem(NameBox.Text) : null;
        NameProblem.Text = problem ?? "";
        NameProblem.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;

        if (_merge is { WhyNot: null } merge && problem == null && SelectedBlock is { } block)
            _merged = merge.Apply(new MergeChoices(block, NameBox.Text, InnerJoin.IsChecked == true ? JoinKind.Inner : JoinKind.Left,
                _pairs.Select(p => p.Pair).OfType<JoinPair>().ToList(), _shown.Where(s => s.Show).Select(s => s.Name).ToList()));

        AddButton.IsEnabled = _merged != null;
        NoteList.ItemsSource = _merged == null ? null : _merged.Notes.Count > 0 ? _merged.Notes : NothingElse;
        var offset = SqlView.VerticalOffset;
        SqlView.Text = _merged == null ? "" : SqlGenerator.Generate(_merged.Query);
        SqlView.ScrollToVerticalOffset(offset);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        WriteSql(); // the last change can still wait for the timer
        if (_merged == null || SelectedTab is not { } tab) return;
        Result = new UseInQueryResult(tab, _merged, NameBox.Text.Trim());
        DialogResult = true;
    }
}
