namespace LeanSQL.Services.History;

/// <summary>
/// The last runs, newest first, in one encrypted file (%APPDATA%\LeanSQL\history.dat). Windows encrypts it for the current Windows account,
/// the same as it encrypts saved passwords. There is no copy in memory: each action reads the file. Thus, two windows of LeanSQL
/// use the same history. Only the runs that did not end are in memory. A failure never disturbs a run.
/// </summary>
/// <param name="limit">The number of runs to keep, from the settings. 0: the history is off.</param>
public sealed class RunHistory(EncryptedFile<RunRecord> file, Func<int> limit)
{
    internal const string FileName = "history.dat";

    public static RunHistory Current { get; } = ForTheApp();

    private static RunHistory ForTheApp()
    {
        var history = new RunHistory(new(FileName), () => App.Settings.KeepHistory ? App.Settings.HistoryRuns : 0);
        AppSettings.Saved += (_, _) => history.ApplySettings();
        return history;
    }

    /// <summary>If the history is off, it gets no new runs. The saved runs still show.</summary>
    public bool IsOn => limit() > 0;

    private readonly List<RunRecord> _running = new(); // newest first
    private int _applied = limit();
    private string? _saveProblem;

    /// <summary>The runs, the settings of the history or a problem with the file changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The runs in progress and the saved runs, and the reason if a run is missing because the app could not use the file.</summary>
    public (IReadOnlyList<RunRecord> Runs, string? Problem) Read()
    {
        try
        {
            return (InProgress.Concat(file.Load()).ToList(), _saveProblem);
        }
        catch (Exception ex) when (AppFile.IsProblem(ex))
        {
            return (InProgress.ToList(), $"Couldn't read the history: {ex.Message}");
        }
    }

    /// <summary>The number of runs in the file. 0 if the app cannot read it.</summary>
    public int SavedRuns => Read().Runs.Count(r => r.Outcome != RunOutcome.Running);

    private IEnumerable<RunRecord> InProgress => IsOn ? _running : Array.Empty<RunRecord>();

    /// <summary>The run is in progress. The file gets it when it ends.</summary>
    public void Start(RunRecord run)
    {
        _running.Insert(0, run);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Saves a run that ended, but not if the user switched the history off during the run.</summary>
    public void End(RunRecord run)
    {
        _running.RemoveAll(run.IsSameRun);
        try
        {
            if (IsOn) Save(file.Load().Prepend(run)); // if the read fails, do not write: the old runs stay safe
            _saveProblem = null;
        }
        catch (Exception ex) when (AppFile.IsProblem(ex))
        {
            _saveProblem = $"The last run wasn't saved: {ex.Message}";
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The settings were saved. A lower number removes the oldest runs immediately.</summary>
    internal void ApplySettings()
    {
        if (limit() == _applied) return; // the app also saves the settings for a different theme, for example
        _applied = limit();
        try
        {
            if (IsOn && file.Load() is var runs && runs.Count > limit()) Save(runs);
        }
        catch (Exception ex) when (AppFile.IsProblem(ex))
        {
            // The end of the next run removes them.
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Deletes all saved runs. The runs in progress stay: the file gets them when they end.
    /// </summary>
    /// <exception cref="System.IO.IOException">The app cannot delete the file. Then nothing changes.</exception>
    public void Clear()
    {
        file.Delete();
        _saveProblem = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Save(IEnumerable<RunRecord> runs) => file.Save(runs.Take(limit()).ToList());
}
