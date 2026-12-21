using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeanSQL.Services;

/// <summary>JSON files in %APPDATA%\LeanSQL. Writes are atomic (temp file + rename).</summary>
public static class AppData
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LeanSQL");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Reads a file; a missing or unreadable file gives a fresh default instead of an error.</summary>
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
            // A damaged settings file must never stop the app from starting.
        }
        return new T();
    }

    public static void Save<T>(string fileName, T value)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, fileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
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

    private int _rowLimit = DefaultRowLimit;

    public ThemeKind Theme { get; set; } = ThemeKind.Dark;

    /// <summary>Rows per result set kept in memory for the grid; the rest go to a temp file (always exported).</summary>
    public int MaxRowsPerResult
    {
        get => _rowLimit;
        set => _rowLimit = Math.Clamp(value, MinRowLimit, MaxRowLimit);
    }

    /// <summary>The query builder writes a "-- LeanSQL layout:" line into its SQL, so the boxes come back where they were.</summary>
    public bool BuilderLayoutComment { get; set; } = true;

    /// <summary>When a Windows notification says a query finished.</summary>
    public NotifyMode NotifyWhenDone { get; set; } = NotifyMode.InBackground;

    /// <summary>SmartAssist: underline mistakes as you type (unknown names, syntax errors).</summary>
    public bool SmartAssist { get; set; } = true;
    public bool SmartAssistNames { get; set; } = true;
    public bool SmartAssistSyntax { get; set; } = true;

    /// <summary>The autocomplete list while typing (Ctrl+Space still opens it when this is off).</summary>
    public bool Autocomplete { get; set; } = true;

    /// <summary>Parameter hints inside function calls, and help when hovering a function name.</summary>
    public bool FunctionHelp { get; set; } = true;

    /// <summary>Performance Analyzer board: compare a run with the query's previous one even when its SQL was edited in between.</summary>
    public bool CompareAcrossSqlChanges { get; set; } = true;

    /// <summary>The filter box also filters the Table Organizer; off hides it while the organizer is showing.</summary>
    public bool OrganizerFilter { get; set; } = true;

    /// <summary>Shortcuts set in Settings, by command name (only those that differ from the built-in ones).</summary>
    public Dictionary<string, List<string>>? KeyBindings { get; set; }

    /// <summary>Database analysis: schemas left out, by "server|database" (see Analysis.LeaveOut.Key). Missing = the defaults.</summary>
    public Dictionary<string, List<string>>? AnalysisLeaveOut { get; set; }

    /// <summary>Database Analyzer: guessed links on the schema map (also the map's own switch; off by default).</summary>
    public bool AnalysisGuessLinks { get; set; }

    /// <summary>Database Analyzer: which map modes guessed links show in (and count as links in).</summary>
    public GuessLinksIn AnalysisGuessLinksIn { get; set; } = GuessLinksIn.Both;

    /// <summary>Database Analyzer: guess links only between tables with the same app prefix (text before the first _).</summary>
    public bool AnalysisGuessSamePrefix { get; set; }

    public static AppSettings Load() => AppData.Load<AppSettings>(FileName);
    public void Save()
    {
        AppData.Save(FileName, this);
        Saved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Settings were saved: features that read them at work (SmartAssist, …) look again.</summary>
    public static event EventHandler? Saved;
}

/// <summary>When to show "query finished" notifications.</summary>
/// <summary>Which schema map modes guessed links show in.</summary>
public enum GuessLinksIn { AroundATable, WholeDatabase, Both }

public enum NotifyMode
{
    /// <summary>Only when LeanSQL isn't in front, or the query's tab isn't the one showing.</summary>
    InBackground,
    Always,
    Never
}
