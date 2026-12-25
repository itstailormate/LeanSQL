using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeanSQL.Services;

/// <summary>The files in %APPDATA%\LeanSQL, most of them JSON. Each write is atomic (temp file, then rename).</summary>
public static class AppData
{
    public static readonly string Folder = DataLocation.Current.Folder;

    private const string DamagedCopy = ".bad";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Reads a file. If there is no file, the result is a new default value. If the file is not valid JSON, the method copies it to
    /// "name.bad" first, and the result is a default value too. If the app cannot read or copy the file, the method throws an exception.
    /// Thus, the caller knows that it must not save.
    /// </summary>
    internal static (T Value, bool Damaged) LoadStrict<T>(string fileName, string? folder = null) where T : new()
    {
        var path = Path.Combine(folder ?? Folder, fileName);
        if (!File.Exists(path)) return (new T(), false);
        var text = File.ReadAllText(path);
        try
        {
            return (JsonSerializer.Deserialize<T>(text, Json) ?? new T(), false);
        }
        catch (JsonException)
        {
            File.Copy(path, path + DamagedCopy, overwrite: true);
            return (new T(), true);
        }
    }

    public static void Save<T>(string fileName, T value, string? folder = null) =>
        WriteBytes(fileName, JsonSerializer.SerializeToUtf8Bytes(value, Json), folder);

    /// <summary>The content of a file. Null if there is no file. If the app cannot read the file, the method throws an exception.</summary>
    public static byte[]? ReadBytes(string fileName)
    {
        var path = Path.Combine(Folder, fileName);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>Deletes a file and its damaged copy, if there is one. If the app cannot delete the file, the method throws an exception.</summary>
    public static void Delete(string fileName, string? folder = null)
    {
        var path = Path.Combine(folder ?? Folder, fileName);
        foreach (var file in new[] { path, path + ".tmp", path + DamagedCopy }) // a write that stopped can leave its temp file
            if (File.Exists(file)) File.Delete(file);
    }

    /// <param name="toDisk">Waits until the disk has the content. Without this, a power cut can leave an empty file.</param>
    public static void WriteBytes(string fileName, byte[] content, string? folder = null, bool toDisk = false)
    {
        folder ??= Folder;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName);
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(content);
            file.Flush(flushToDisk: toDisk);
        }
        File.Move(temp, path, overwrite: true);
    }
}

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

    private string? _folder; // null: the folder of the app

    /// <summary>
    /// Reads the settings. If the app cannot read them, it uses the default settings with the history off: possibly the user switched the
    /// history off.
    /// </summary>
    /// <param name="folder">For tests: the location of the file.</param>
    public static AppSettings Load(string? folder = null)
    {
        AppSettings settings;
        try
        {
            (settings, var damaged) = AppData.LoadStrict<AppSettings>(FileName, folder);
            if (damaged) settings.File = SettingsFile.Damaged;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings = new AppSettings { File = SettingsFile.Locked };
        }
        if (settings.File != SettingsFile.Read) settings.KeepHistory = false;
        settings._folder = folder;
        return settings;
    }

    public static void DeleteFile() => AppData.Delete(FileName);

    /// <summary>Saves the settings. If the app could not read the file, it does not replace the file until the next start.</summary>
    public void Save()
    {
        if (File != SettingsFile.Locked) AppData.Save(FileName, this, _folder);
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

/// <summary>When to show "query finished" notifications.</summary>
/// <summary>The schema map modes that show guessed links.</summary>
public enum GuessLinksIn { AroundATable, WholeDatabase, Both }

public enum NotifyMode
{
    /// <summary>Only if LeanSQL is not in front, or if the tab of the query is not the visible tab.</summary>
    InBackground,
    Always,
    Never
}
