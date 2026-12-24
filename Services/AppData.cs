using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeanSQL.Services;

/// <summary>The files in %APPDATA%\LeanSQL, most of them JSON. Each write is atomic (temp file, then rename).</summary>
public static class AppData
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LeanSQL");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Reads a file. If the file is missing or the app cannot read it, the method returns a new default value, not an
    /// error.
    /// </summary>
    public static T Load<T>(string fileName) where T : new()
    {
        try
        {
            var path = Path.Combine(Folder, fileName);
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new T();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged settings file must never stop the start of the app.
        }
        return new T();
    }

    public static void Save<T>(string fileName, T value) => WriteBytes(fileName, JsonSerializer.SerializeToUtf8Bytes(value, Json));

    /// <summary>The content of a file. Null if there is no file. If the app cannot read the file, the method throws an exception.</summary>
    public static byte[]? ReadBytes(string fileName)
    {
        var path = Path.Combine(Folder, fileName);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>Deletes a file, if there is one. If the app cannot delete the file, the method throws an exception.</summary>
    public static void Delete(string fileName)
    {
        var path = Path.Combine(Folder, fileName);
        foreach (var file in new[] { path, path + ".tmp" }) // a write that stopped can leave its temp file
            if (File.Exists(file)) File.Delete(file);
    }

    public static void WriteBytes(string fileName, byte[] content)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, fileName);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, content);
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

    public static AppSettings Load() => AppData.Load<AppSettings>(FileName);
    public static void DeleteFile() => AppData.Delete(FileName);

    public void Save()
    {
        AppData.Save(FileName, this);
        RaiseSaved();
    }

    public void RaiseSaved() => Saved?.Invoke(this, EventArgs.Empty);

    /// <summary>The settings were saved, or they are the default settings again. Features that read the settings while they operate (SmartAssist, …) read them again.</summary>
    public static event EventHandler? Saved;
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
