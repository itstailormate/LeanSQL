using LeanSQL.Services;
using LeanSQL.Services.History;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views;

/// <summary>
/// Puts each run of this panel in the history (<see cref="RunHistory"/>), also a run that the close of its tab stops. The history is only an
/// addition: whatever fails in it, the query still runs, and its results still show.
/// </summary>
public partial class ResultsPanel
{
    private RunRecord? _record; // the current run, if it goes to the history

    /// <summary>The history finds the open tab of a run with this id.</summary>
    public Guid TabId { get; } = Guid.NewGuid();

    private void BeginRecord(string script, string? database)
    {
        if (!_runMode.GoesToHistory()) return;
        IgnoreFailure(() =>
        {
            var tab = TabTitle?.Invoke() ?? "Query";
            _record = RunRecord.Start(TabId, _runStarted, _alone == null ? tab : $"{tab} · {_alone.Name}",
                Connection.Session.Server, Connection.Session.UserLabel, database ?? Database, script);
            RunHistory.Current.Start(_record);
        });
    }

    private void EndRecord(QueryRunResult result, int lineOffset) =>
        SaveRecord(record => record.End(result, DateTime.Now - _runStarted, lineOffset));

    /// <summary>The tab closes during the run. The app can end before the run does. Thus, the panel saves the run now.</summary>
    private void StopRecord() => SaveRecord(record => record.Stop(DateTime.Now - _runStarted, LastRowCount));

    private void SaveRecord(Func<RunRecord, RunRecord> end)
    {
        if (_record is not { } record) return;
        _record = null;
        IgnoreFailure(() => RunHistory.Current.End(end(record)));
    }

    private static void IgnoreFailure(Action action)
    {
        try { action(); }
        catch (Exception) { /* the history shows a problem with its file in its own window */ }
    }
}
