using System.ComponentModel;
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

/// <summary>The number of items that LeanSQL saved, for the question before a delete.</summary>
/// <param name="Unsaved">The queries that a crash left.</param>
internal sealed record SavedCounts(int Favourites = 0, int Passwords = 0, int Folders = 0, int Runs = 0, int Unsaved = 0);

/// <summary>
/// Deletes the data that LeanSQL saved on this computer. The stores of the main window also forget their data. If not, they write it back
/// with the next change. Open tabs and connections stay.
/// </summary>
public sealed class SavedData(FavouritesStore favourites, OrganizerStore organizer)
{
    /// <summary>One kind of saved data.</summary>
    /// <param name="Part">The part that it belongs to. <see cref="SavedDataPart.Everything"/>: only a delete of all data removes it.</param>
    /// <param name="Name">Its name, if the delete fails.</param>
    /// <param name="InQuestion">What the question tells about it. Empty if there is nothing to tell.</param>
    private sealed record Item(SavedDataPart Part, string Name, Func<SavedCounts, IEnumerable<string>> InQuestion, Action<SavedData> Delete);

    /// <summary>All data, in the order of the question.</summary>
    private static readonly IReadOnlyList<Item> Items = new Item[]
    {
        new(SavedDataPart.Preferences, "Settings", _ => new[] { "your settings", "shortcuts" }, _ => App.ResetSettings()),
        new(SavedDataPart.Preferences, "Favourites", c => Number(c.Favourites, "favourite", "favourites"), d => d.Favourites.Clear()),
        new(SavedDataPart.Preferences, "Saved passwords", c => Number(c.Passwords, "saved password", "saved passwords"),
            _ => CredentialStore.DeleteAll()),
        new(SavedDataPart.Preferences, "Table Organizer folders", c => Number(c.Folders, "Table Organizer folder", "Table Organizer folders"),
            d => d.Organizer.Clear()),
        new(SavedDataPart.History, "History", c => Number(c.Runs, "run of the history", "runs of the history"), _ => RunHistory.Current.Clear()),
        new(SavedDataPart.Everything, "Unsaved queries of a crash", c => Number(c.Unsaved, "query that a crash left", "queries that a crash left"),
            _ => RecoveryStore.Current.DeleteAll()),
        new(SavedDataPart.Everything, "Documentation page", _ => Array.Empty<string>(), _ => Documentation.Delete()),
        new(SavedDataPart.Everything, "Files of large results", _ => Array.Empty<string>(), _ => TempStore.DeleteLeftovers())
    };

    private static IEnumerable<Item> ItemsOf(SavedDataPart part) => Items.Where(i => i.Part == part || part == SavedDataPart.Everything);

    private static IEnumerable<string> Number(int count, string one, string more) =>
        count == 0 ? Array.Empty<string>() : new[] { $"{count} {(count == 1 ? one : more)}" };

    private FavouritesStore Favourites => favourites;
    private OrganizerStore Organizer => organizer;

    /// <summary>What a delete of this part removes and changes now, in sentences for the user.</summary>
    public string Describe(SavedDataPart part)
    {
        var counts = new SavedCounts(favourites.Items.Count, CredentialStore.Count(), CountFolders(organizer.Folders), RunHistory.Current.SavedRuns,
            RecoveryStore.Current.LeftOverCount);
        return $"This deletes {List(part, counts)}. {Effect(part, App.Settings.KeepHistory, counts.Runs)}You can't undo this.";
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

    internal static string List(SavedDataPart part, SavedCounts counts)
    {
        var texts = ItemsOf(part).SelectMany(i => i.InQuestion(counts)).ToList();
        return texts.Count == 0 ? "the history" : texts.Count == 1 ? texts[0] : string.Join(", ", texts.SkipLast(1)) + " and " + texts[^1];
    }

    private static int CountFolders(IReadOnlyList<OrganizerFolder> folders) => folders.Sum(f => 1 + CountFolders(f.Folders));

    /// <summary>
    /// Deletes a part. An item that fails does not stop the other items. Returns the reasons of the failures; an empty list if all is deleted.
    /// </summary>
    public IReadOnlyList<string> Delete(SavedDataPart part)
    {
        var problems = new List<string>();
        foreach (var item in ItemsOf(part))
        {
            try { item.Delete(this); }
            catch (Exception ex) when (AppFile.IsProblem(ex) || ex is Win32Exception) { problems.Add($"{item.Name}: {ex.Message}"); }
        }
        return problems;
    }
}
