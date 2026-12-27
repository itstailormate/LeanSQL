using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeanSQL.Services;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views;

/// <summary>
/// The results area that the two types of tab put below their editor or canvas. It folds to its heading
/// (click it, or push Ctrl+R). Drag its top edge to change its size. It opens automatically when results come.
/// The heading shows "RESULTS · Query completed · 1,234 rows · 0:01.2". Thus, a folded area still shows the result of the run.
/// </summary>
public partial class ResultsArea : UserControl
{
    private FoldingPane? _pane;
    private Subscriptions? _events;

    public ResultsArea()
    {
        InitializeComponent();
        Results.StateChanged += (_, _) => UpdateSummary();
        Results.ContentArrived += (_, _) => Open();

        // The tooltip of the heading shows the current Ctrl+R shortcut. Listen for changes only while it is on the screen.
        Loaded += (_, _) =>
        {
            _events?.Dispose();
            _events = new Subscriptions().OnShortcutsChanged((_, _) => ShowShortcut());
            ShowShortcut();
        };
        Unloaded += (_, _) => _events?.Dispose();
    }

    private void ShowShortcut() =>
        Heading.ToolTip = KeyBindings.Tip("Fold or unfold the results", AppCommand.ToggleResults);

    public ResultsPanel Results => ResultsView;

    /// <summary>
    /// Puts the area in <paramref name="row"/> of its parent grid. <paramref name="rowAbove"/> (the editor or canvas)
    /// gives or gets the space when the area changes its size. If <paramref name="hiddenUntilFirstRun"/> is true, the
    /// area is hidden until the first results.
    /// </summary>
    public void Attach(RowDefinition row, RowDefinition rowAbove, double height, bool hiddenUntilFirstRun)
    {
        _pane = new FoldingPane(row, rowAbove, this, ResultsView, Chevron, Grip, height);
        if (hiddenUntilFirstRun) _pane.SetShown(false);
    }

    /// <summary>Ctrl+R: folds or unfolds the area. It does nothing while the area is hidden, before the first run.</summary>
    public void Toggle()
    {
        if (_pane is { IsShown: true }) _pane.Toggle();
    }

    /// <summary>Results came: the area shows and is open.</summary>
    private void Open()
    {
        _pane?.SetShown(true);
        _pane?.SetFolded(false);
    }

    private void Heading_Click(object sender, MouseButtonEventArgs e) => _pane?.Toggle();

    private void UpdateSummary()
    {
        var parts = new List<string> { Results.StatusText };
        if (Results.LastRowCount is long rows) parts.Add(ResultText.RowCount(rows));
        if (Results.LastElapsed is TimeSpan t) parts.Add(PlanFormat.Time(t));
        Summary.Text = "   " + string.Join(" · ", parts);
    }
}
