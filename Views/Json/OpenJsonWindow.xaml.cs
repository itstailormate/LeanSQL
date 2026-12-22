using System.Windows;
using LeanSQL.Builder.OpenJson;
using LeanSQL.Services;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views.Json;

/// <summary>
/// The OPENJSON writer: the keys of an array as columns, the SQL that reads them, and a preview. The rules are in
/// <see cref="OpenJsonQuery"/> and <see cref="OpenJsonSql"/>. This window only shows the choices and changes them.
/// </summary>
public partial class OpenJsonWindow : Window
{
    private readonly OpenJsonQuery _query;
    private readonly Subscriptions _events = new();
    private readonly List<KeptRow> _kept;
    private readonly bool _ready;
    private bool _paused; // many choices change together: write the SQL one time, after them
    private string _sql = "";

    public OpenJsonWindow(ServerSession session, string database, string column, OpenJsonQuery query)
    {
        InitializeComponent();
        Theme.Attach(this);
        Session = session;
        _query = query;
        Title = $"Read {string.Join(" → ", query.Levels.Where(l => l.Level.Members.Count > 0).Select(l => l.Level.Name).Prepend(column))} as rows — LeanSQL";

        SqlEditor.Configure(SqlView);
        _events.OnThemeChanged((_, _) => SqlEditor.ApplyTheme(SqlView));
        ResultsArea.Attach(ResultsRow, ChoicesRow, 300, hiddenUntilFirstRun: true);
        Results.Attach(session, database);
        Results.StateChanged += (_, _) => UpdateActions();

        KeptList.ItemsSource = _kept = query.Kept.Select(k => new KeptRow(k, WriteSql)).ToList();
        LevelList.ItemsSource = Levels();
        NoteList.ItemsSource = Notes();
        Closed += (_, _) =>
        {
            _events.Dispose();
            Results.Dispose(); // also cancels a preview that runs
        };

        _ready = true;
        WriteSql();
    }

    public ServerSession Session { get; }
    public ResultsPanel Results => ResultsArea.Results;

    /// <summary>The SQL to open in a new query tab.</summary>
    public event EventHandler<string>? QueryRequested;

    /// <summary>The SQL to open in Visual Query. The main window closes the writer if Visual Query can open the SQL.</summary>
    public event EventHandler<string>? VisualQueryRequested;

    /// <summary>The selected array first, then the arrays around it. An outer array without other keys does not show.</summary>
    private List<LevelRows> Levels()
    {
        var levels = new List<LevelRows>();
        for (var i = _query.Levels.Count - 1; i >= 0; i--)
        {
            var (level, keys) = _query.Levels[i];
            var selected = i == _query.Levels.Count - 1;
            if (!selected && keys.Count == 0) continue;
            levels.Add(new LevelRows(selected ? $"Columns from each item of {level.Name}" : $"Columns from {level.Name} (outer level)",
                keys.Select(k => new KeyRow(k, WriteSql)).ToList()));
        }
        return levels;
    }

    private List<string> Notes()
    {
        var notes = _query.Source.Notes.ToList();
        if (_query.GuardJson) notes.Add("Some rows don't hold valid JSON. They count as rows without items.");
        notes.Add(_query.Levels[^1].Keys.Count == 0
            ? $"No keys found in the {Rows(_query.SampleRows)} LeanSQL looked at."
            : $"Keys and types come from {Rows(_query.SampleRows)}. Check a type if other rows hold longer or different values.");
        return notes;
    }

    private static string Rows(int count) => count == 1 ? "1 row" : $"{count:N0} rows";

    // ───────────────────────────── choices ─────────────────────────────

    /// <summary>A choice changed: write the SQL again, at the same scroll position.</summary>
    private void WriteSql()
    {
        if (!_ready || _paused) return;
        var offset = SqlView.VerticalOffset;
        _sql = OpenJsonSql.Write(_query);
        SqlView.Text = _sql;
        SqlView.ScrollToVerticalOffset(offset);
        UpdateActions();
    }

    private void Empty_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return; // during InitializeComponent
        _query.KeepEmpty = KeepEmpty.IsChecked == true;
        WriteSql();
    }

    private void Name_LostFocus(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.DataContext as KeyRow)?.EndName();

    private void TickAll_Click(object sender, RoutedEventArgs e) => TakeAll(sender, true);
    private void Clear_Click(object sender, RoutedEventArgs e) => TakeAll(sender, false);
    private void TickAllKept_Click(object sender, RoutedEventArgs e) => ChangeAll(_kept, row => row.Keep = true);
    private void ClearKept_Click(object sender, RoutedEventArgs e) => ChangeAll(_kept, row => row.Keep = false);

    private void TakeAll(object sender, bool take)
    {
        if ((sender as FrameworkElement)?.DataContext is LevelRows level) ChangeAll(level.Keys, row => row.Take = take);
    }

    private void ChangeAll<T>(IEnumerable<T> rows, Action<T> change)
    {
        _paused = true;
        foreach (var row in rows) change(row);
        _paused = false;
        WriteSql();
    }

    // ───────────────────────────── actions ─────────────────────────────

    /// <summary>
    /// The preview and a new query tab use their own connection. Thus, they cannot see a #temp table of the tab. The user can
    /// copy the SQL to that tab.
    /// </summary>
    private void UpdateActions()
    {
        var canRun = _query.HasColumns && !_query.Source.UsesTempTable;
        var hasVariables = _query.Source.Prologue.Length > 0; // Visual Query holds one SELECT, without DECLARE
        PreviewButton.Content = Results.IsRunning ? "Cancel" : $"Preview top {RunModes.PreviewRows}";
        PreviewButton.IsEnabled = Results.IsRunning || canRun;
        CopyButton.IsEnabled = _query.HasColumns;
        OpenButton.IsEnabled = canRun;
        VisualQueryButton.IsEnabled = canRun && !hasVariables;
        ActionNote.Text = !_query.HasColumns ? "Tick at least one column."
            : _query.Source.UsesTempTable ? "Your query reads a #temp table, which only its own tab can see. Copy the SQL and run it there."
            : hasVariables ? "Visual Query can't hold the variables of your query. Open it in a new query."
            : "";
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (Results.IsRunning) Results.Cancel();
        else _ = Results.RunAsync(_sql, mode: RunMode.Preview);
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => ClipboardText.Copy(_sql);

    private void VisualQuery_Click(object sender, RoutedEventArgs e) => VisualQueryRequested?.Invoke(this, _sql);

    /// <summary>The SQL goes to a query tab. Then the writer closes, so that its windows do not collect.</summary>
    private void Open_Click(object sender, RoutedEventArgs e)
    {
        QueryRequested?.Invoke(this, _sql);
        Close();
    }
}
