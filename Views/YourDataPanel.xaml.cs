using System.Windows;
using System.Windows.Controls;
using LeanSQL.Services;
using LeanSQL.Services.History;

namespace LeanSQL.Views;

/// <summary>
/// Settings › Your Data: the user selects a part of the saved data, and answers a last question that lists what goes. The deletion itself is
/// in <see cref="SavedData"/>. It does not wait for Save.
/// </summary>
public partial class YourDataPanel : UserControl, IDisposable
{
    private readonly Subscriptions _events = new();
    private readonly string _historyHint;
    private SavedData? _data;

    public YourDataPanel()
    {
        InitializeComponent();
        _historyHint = HistoryHint.Text;
        _events.OnHistoryChanged((_, _) => ShowHistory()); // a run can end while the settings are open
        ShowHistory();
    }

    /// <summary>Call this one time, before the user can delete.</summary>
    public void Attach(SavedData data) => _data = data;

    /// <summary>The settings have their default values again. The settings window shows the old ones, thus it must close.</summary>
    public event EventHandler? PreferencesDeleted;

    /// <summary>The history is off if it has no saved runs. A file that the app cannot read now can contain runs.</summary>
    private void ShowHistory()
    {
        var (runs, problem) = RunHistory.Current.Read();
        var hasRuns = problem != null || runs.Any(r => r.Outcome != RunOutcome.Running);
        if (!hasRuns) HistoryChoice.IsChecked = false;
        HistoryChoice.IsEnabled = hasRuns;
        HistoryHint.Text = hasRuns ? _historyHint : "There are no saved runs.";
        DeleteButton.IsEnabled = Part != null;
    }

    private SavedDataPart? Part =>
        HistoryChoice.IsChecked == true ? SavedDataPart.History
        : PreferencesChoice.IsChecked == true ? SavedDataPart.Preferences
        : EverythingChoice.IsChecked == true ? SavedDataPart.Everything
        : null;

    private void Choice_Checked(object sender, RoutedEventArgs e) => DeleteButton.IsEnabled = true;

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_data == null || Part is not { } part) return;
        var (kind, question) = part switch
        {
            SavedDataPart.History => (DialogKind.Warning, "Delete the query history?"),
            SavedDataPart.Preferences => (DialogKind.Warning, "Delete your preferences?"),
            _ => (DialogKind.Error, "Delete everything that LeanSQL saved?")
        };
        var owner = Window.GetWindow(this);
        if (!ThemedDialog.ConfirmKeeping(owner, kind, question, _data.Describe(part), "Delete", "Keep")) return;

        var problems = _data.Delete(part);
        if (problems.Count > 0)
            ThemedDialog.Notify(owner, DialogKind.Warning, "Couldn't delete all of it", string.Join("\n", problems));
        if (part != SavedDataPart.History) PreferencesDeleted?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _events.Dispose();
}
