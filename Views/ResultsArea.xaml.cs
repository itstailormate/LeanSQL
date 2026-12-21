using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// The results area both kinds of tab put under their editor or canvas: it folds to its heading
/// (click it, or Ctrl+R), is resized by dragging its top edge, and opens by itself when results arrive.
/// The heading reads "RESULTS · Query completed · 1,234 rows · 0:01.2", so a folded area still says how the run went.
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

        // The heading's tooltip names the current Ctrl+R shortcut; listen for changes only while on screen.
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
    /// Places the area in <paramref name="row"/> of its parent grid; <paramref name="rowAbove"/> (the editor or canvas)
    /// gives or takes the room when it's resized. Hidden until the first results when <paramref name="hiddenUntilFirstRun"/>.
    /// </summary>
    public void Attach(RowDefinition row, RowDefinition rowAbove, double height, bool hiddenUntilFirstRun)
    {
        _pane = new FoldingPane(row, rowAbove, this, ResultsView, Chevron, Grip, height);
        if (hiddenUntilFirstRun) _pane.SetShown(false);
    }

    /// <summary>Ctrl+R: folds or unfolds the area (nothing while it's hidden, before the first run).</summary>
    public void Toggle()
    {
        if (_pane is { IsShown: true }) _pane.Toggle();
    }

    /// <summary>Results arrived: shown and open.</summary>
    private void Open()
    {
        _pane?.SetShown(true);
        _pane?.SetFolded(false);
    }

    private void Heading_Click(object sender, MouseButtonEventArgs e) => _pane?.Toggle();

    private void UpdateSummary()
    {
        var parts = new List<string> { Results.StatusText };
        if (Results.LastRowCount is long rows) parts.Add($"{rows:N0} rows");
        if (Results.LastElapsed is TimeSpan t) parts.Add(t.ToString(@"m\:ss\.f"));
        Summary.Text = "   " + string.Join(" · ", parts);
    }
}
