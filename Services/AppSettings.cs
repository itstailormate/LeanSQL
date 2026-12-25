namespace LeanSQL.Services;

/// <summary>User preferences (settings.json).</summary>
public sealed class AppSettings
{
    private const string FileName = "settings.json";

    public const int MinRowLimit = 1_000;
    public const int MaxRowLimit = 1_000_000;
    public const int DefaultRowLimit = 100_000;

    public const int MaxDefaultTop = 1_000_000;
    public const int MaxHistoryRuns = 25;
    public const int DefaultHistoryRuns = 10;

    private int _rowLimit = DefaultRowLimit;
    private int _defaultTop = 100;
    private int _historyRuns = DefaultHistoryRuns;

    public ThemeKind Theme { get; set; } = ThemeKind.Dark;

    /// <summary>
    /// The number of rows in each result set that the grid keeps in memory. The other rows go to a temp file (exports
    /// always include them).
    /// </summary>
    public int MaxRowsPerResult
    {
        get => _rowLimit;
        set => _rowLimit = Math.Clamp(value, MinRowLimit, MaxRowLimit);
    }

    /// <summary>Visual Query: the number that the TOP box starts with. A new query does not use TOP until the user ticks it.</summary>
    public int DefaultTop
    {
        get => _defaultTop;
        set => _defaultTop = Math.Clamp(value, 1, MaxDefaultTop);
    }

    /// <summary>Saves the runs in the history. If this is off, there are no new runs, but the saved runs stay until the user deletes them.</summary>
    public bool KeepHistory { get; set; } = true;

    /// <summary>The number of runs that the history keeps.</summary>
    public int HistoryRuns
    {
        get => _historyRuns;
        set => _historyRuns = Math.Clamp(value, 1, MaxHistoryRuns);
    }

    /// <summary>
    /// The query builder writes a "-- LeanSQL layout:" line into its SQL. Thus, the boxes go back to their old
    /// positions.
    /// </summary>
    public bool BuilderLayoutComment { get; set; } = true;

    /// <summary>When a Windows notification tells that a query is complete.</summary>
    public NotifyMode NotifyWhenDone { get; set; } = NotifyMode.InBackground;

    /// <summary>SmartAssist: underline mistakes while you type (unknown names, syntax errors).</summary>
    public bool SmartAssist { get; set; } = true;
    public bool SmartAssistNames { get; set; } = true;
    public bool SmartAssistSyntax { get; set; } = true;

    /// <summary>The autocomplete list while you type. If this is off, Ctrl+Space still opens the list.</summary>
    public bool Autocomplete { get; set; } = true;

    /// <summary>Parameter hints in function calls, and help when the mouse is on a function name.</summary>
    public bool FunctionHelp { get; set; } = true;

    /// <summary>
    /// Performance Analyzer board: compare a run with the previous run of the query, also if the user edited its SQL
    /// between the runs.
    /// </summary>
    public bool CompareAcrossSqlChanges { get; set; } = true;

    /// <summary>
    /// The filter box also filters the Table Organizer. If this is off, the filter box is hidden while the organizer
    /// shows.
    /// </summary>
    public bool OrganizerFilter { get; set; } = true;

    /// <summary>
    /// The shortcuts set in Settings, by command name (only the shortcuts that are different from the built-in
    /// shortcuts).
    /// </summary>
    public Dictionary<string, List<string>>? KeyBindings { get; set; }

    /// <summary>
    /// Database analysis: the schemas that are left out, by "server|database" (refer to Analysis.LeaveOut.Key). If
    /// missing, the defaults apply.
    /// </summary>
    public Dictionary<string, List<string>>? AnalysisLeaveOut { get; set; }

    /// <summary>Database Analyzer: guessed links on the schema map. This is also the switch on the map. It is off by default.</summary>
    public bool AnalysisGuessLinks { get; set; }

    /// <summary>Database Analyzer: the map modes that show guessed links (and count them as links).</summary>
    public GuessLinksIn AnalysisGuessLinksIn { get; set; } = GuessLinksIn.Both;

    /// <summary>Database Analyzer: guess links only between tables with the same app prefix (the text before the first _).</summary>
    public bool AnalysisGuessSamePrefix { get; set; }

    /// <summary>What the app found at the start. If it is not <see cref="SettingsFile.Read"/>, these are the default settings.</summary>
    internal SettingsFile File { get; private set; }

    private JsonFile<AppSettings> _file = new(FileName);

    /// <summary>
    /// Reads the settings. If the app cannot read them, it uses the default settings with the history off: possibly the user switched the
    /// history off.
    /// </summary>
    /// <param name="folder">For tests: the location of the file.</param>
    public static AppSettings Load(string? folder = null)
    {
        var file = new JsonFile<AppSettings>(FileName, folder);
        AppSettings settings;
        try
        {
            (settings, var damaged) = file.Load();
            if (damaged) settings.File = SettingsFile.Damaged;
        }
        catch (Exception ex) when (AppFile.IsProblem(ex))
        {
            settings = new AppSettings { File = SettingsFile.Locked };
        }
        if (settings.File != SettingsFile.Read) settings.KeepHistory = false;
        settings._file = file;
        return settings;
    }

    public static void DeleteFile() => new AppFile(FileName).Delete();

    /// <summary>Saves the settings. If the app could not read the file, it does not replace the file until the next start.</summary>
    public void Save()
    {
        if (File != SettingsFile.Locked) _file.Save(this);
        RaiseSaved();
    }

    public void RaiseSaved() => Saved?.Invoke(this, EventArgs.Empty);

    /// <summary>The settings were saved, or they are the default settings again. Features that read the settings while they operate (SmartAssist, …) read them again.</summary>
    public static event EventHandler? Saved;
}

/// <summary>The state of settings.json at the start.</summary>
internal enum SettingsFile
{
    /// <summary>The app read the file, or there is no file yet.</summary>
    Read,

    /// <summary>The file is not valid JSON. There is a copy (settings.json.bad).</summary>
    Damaged,

    /// <summary>A different program uses the file, or there is no access.</summary>
    Locked
}

/// <summary>The schema map modes that show guessed links.</summary>
public enum GuessLinksIn { AroundATable, WholeDatabase, Both }

/// <summary>When to show "query finished" notifications.</summary>
public enum NotifyMode
{
    /// <summary>Only if LeanSQL is not in front, or if the tab of the query is not the visible tab.</summary>
    InBackground,
    Always,
    Never
}
