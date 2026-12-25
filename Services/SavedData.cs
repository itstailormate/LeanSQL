using System.ComponentModel;
using System.IO;
using LeanSQL.Services.History;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Services;

/// <summary>What the user can delete. Each value also includes the data that has no use without it.</summary>
public enum SavedDataPart
{
    History,

    /// <summary>Settings, shortcuts, favourites with their passwords, and Table Organizer folders.</summary>
    Preferences,

    /// <summary>The two parts above, the queries that a crash left, the documentation page and leftover files of large results.</summary>
    Everything
}

/// <summary>
/// Deletes the data that LeanSQL saved on this computer. The stores of the main window also forget their data. If not, they write it back
/// with the next change. Open tabs and connections stay.
/// </summary>
public sealed class SavedData(FavouritesStore favourites, OrganizerStore organizer)
{
    /// <summary>What a delete of this part removes and changes now, in sentences for the user.</summary>
    public string Describe(SavedDataPart part)
    {
        var runs = RunHistory.Current.SavedRuns;
        var list = List(part, favourites.Items.Count, CredentialStore.Count(), CountFolders(organizer.Folders), runs,
            part == SavedDataPart.Everything ? RecoveryStore.Current.LeftOverCount : 0);
        return $"This deletes {list}. {Effect(part, App.Settings.KeepHistory, runs)}You can't undo this.";
    }

    /// <summary>
    /// The settings of the history also go back to their defaults. The user did not select the history, thus the question must tell it.
    /// </summary>
    internal static string Effect(SavedDataPart part, bool historyIsOn, int runs)
    {
        if (part == SavedDataPart.History) return "";
        var on = historyIsOn ? "" : "The history is then on again. ";
        var fewer = part == SavedDataPart.Preferences && runs > AppSettings.DefaultHistoryRuns
            ? $"The history then keeps only the {AppSettings.DefaultHistoryRuns} newest of its {runs} runs. " : "";
        return on + fewer;
    }

    internal static string List(SavedDataPart part, int favourites, int passwords, int folders, int runs, int unsaved = 0)
    {
        var items = new List<string>();
        if (part != SavedDataPart.History)
        {
            items.Add("your settings");
            items.Add("shortcuts");
            Add(favourites, "favourite");
            Add(passwords, "saved password");
            Add(folders, "Table Organizer folder");
        }
        if (part != SavedDataPart.Preferences) Add(runs, "run of the history", "runs of the history");
        if (part == SavedDataPart.Everything) Add(unsaved, "query that a crash left", "queries that a crash left");
        return items.Count == 0 ? "the history" : items.Count == 1 ? items[0] : string.Join(", ", items.SkipLast(1)) + " and " + items[^1];

        void Add(int count, string one, string? more = null)
        {
            if (count > 0) items.Add($"{count} {(count == 1 ? one : more ?? one + "s")}");
        }
    }

    private static int CountFolders(IReadOnlyList<OrganizerFolder> folders) => folders.Sum(f => 1 + CountFolders(f.Folders));

    /// <summary>
    /// Deletes a part. A step that fails does not stop the other steps. Returns the reasons of the failures; an empty list if all is deleted.
    /// </summary>
    public IReadOnlyList<string> Delete(SavedDataPart part)
    {
        var problems = new List<string>();
        if (part != SavedDataPart.History)
        {
            Try("Saved passwords", CredentialStore.DeleteAll); // before the favourites, because a favourite has the only name of its password
            Try("Favourites", favourites.Clear);
            Try("Table Organizer folders", organizer.Clear);
            Try("Settings", App.ResetSettings);
            RunHistory.Current.ApplySettings(); // the history has its default settings too
        }
        if (part != SavedDataPart.Preferences && RunHistory.Current.Clear() is { } problem) problems.Add($"History: {problem}");
        if (part == SavedDataPart.Everything)
        {
            Try("Unsaved queries of a crash", RecoveryStore.Current.DeleteAll);
            Try("Documentation page", Documentation.Delete);
            Try("Files of large results", TempStore.DeleteLeftovers);
        }
        return problems;

        void Try(string what, Action delete)
        {
            try { delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { problems.Add($"{what}: {ex.Message}"); }
        }
    }
}
