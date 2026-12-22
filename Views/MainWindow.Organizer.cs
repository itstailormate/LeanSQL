using System.Windows;
using System.Windows.Controls;
using LeanSQL.Explorer;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;
using LeanSQL.Views.Organizer;

namespace LeanSQL.Views;

/// <summary>
/// The Table Organizer part of the main window: the change of views, "Add to Table Organizer" in the Servers view,
/// the requests of the organizer (<see cref="IOrganizerHost"/>), and the items that are "not connected" or "not found".
/// </summary>
public partial class MainWindow : IOrganizerHost
{
    private readonly OrganizerStore _organizer = new();
    private int _stateRun;

    private void InitOrganizer()
    {
        OrganizerPane.Attach(_organizer, this);
        _organizer.Changed += (_, _) => RefreshOrganizerStates();
        RefreshOrganizerStates();
        if (_organizer.LoadFailed)
            Loaded += (_, _) => ThemedDialog.Notify(this, DialogKind.Warning, "Couldn't read your Table Organizer",
                "organizer.json in %APPDATA%\\LeanSQL couldn't be opened (another program may be using it). " +
                "Your folders are safe in that file, but changes you make now won't be saved. Restart LeanSQL to try again.");
    }

    // ───────────────────────────── the two views ─────────────────────────────

    private void ExplorerView_Checked(object sender, RoutedEventArgs e)
    {
        if (Explorer == null || OrganizerPane == null) return; // during InitializeComponent
        var organizer = OrganizerViewButton.IsChecked == true;
        Explorer.Visibility = organizer ? Visibility.Collapsed : Visibility.Visible;
        OrganizerPane.Visibility = organizer ? Visibility.Visible : Visibility.Collapsed;
        UpdateFilterRow();
    }

    /// <summary>Settings › Table Organizer › filter box off: no filter box (and no filter) while the organizer shows.</summary>
    private void UpdateFilterRow()
    {
        var hidden = OrganizerViewButton.IsChecked == true && !App.Settings.OrganizerFilter;
        FilterRow.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        OrganizerPane.ApplyFilter(OrganizerFilterText);
    }

    /// <summary>The filter for the organizer: the filter box, but not if Settings hides the box for the organizer.</summary>
    private string OrganizerFilterText => App.Settings.OrganizerFilter ? FilterBox.Text.Trim() : "";

    /// <summary>
    /// If you drag a table or column from Servers onto the "Table Organizer" button, the view changes to the organizer.
    /// Then you can drop the item on a folder.
    /// </summary>
    private void OrganizerViewButton_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(ExplorerNode)) && e.Data.GetData(typeof(ExplorerNode)) is ExplorerNode node &&
            OrganizerRules.FromExplorer(node) != null)
            OrganizerViewButton.IsChecked = true;
    }

    // ───────────────────────────── Servers view → organizer ─────────────────────────────

    /// <summary>"Add to Table Organizer ▸" for a table or a column of a table in the Servers view.</summary>
    private MenuItem? AddToOrganizerMenu(ExplorerNode node) =>
        OrganizerRules.FromExplorer(node) is { } dropped ? AddToOrganizerMenu(new[] { dropped }, "Add to Table Organizer") : null;

    private MenuItem AddToOrganizerMenu(IReadOnlyList<DroppedTable> items, string header) =>
        FolderMenu.Build(header, _organizer.Folders, folder => AddToOrganizer(folder, items),
            newFolder: () => FolderMenu.AskName(this) is { } name ? _organizer.AddFolder(null, name) : null);

    private void AddToOrganizer(OrganizerFolder folder, IReadOnlyList<DroppedTable> items)
    {
        OrganizerPane.Reveal(folder);
        _organizer.AddTables(folder, items);
        var what = items.Count > 1 ? $"{items.Count} tables"
            : items[0].Column == null ? items[0].Table.Display : $"{items[0].Table.Display}.{items[0].Column}";
        StatusText.Text = $"Added {what} to {folder.Name} in the Table Organizer";
    }

    // ───────────────────────────── IOrganizerHost ─────────────────────────────

    ExplorerNode? IOrganizerHost.NodeFor(OrganizerTable t) =>
        SessionFor(t.Server) is { } s ? ExplorerBuilder.TableNode(s, t.Database, t.Schema, t.Table) : null;

    void IOrganizerHost.SelectTop(OrganizerTable t)
    {
        if (EnsureSession(t.Server, t.Display) is { } session)
            _ = OpenTab(session, t.Database, Metadata.SelectTop(t.Schema, t.Table, t.Columns)).ExecuteAsync();
    }

    void IOrganizerHost.ShowInServers(OrganizerTable t)
    {
        if (EnsureSession(t.Server, t.Display) is { } session) Surface(ShowInServersAsync(session, t));
    }

    void IOrganizerHost.InsertName(OrganizerTable t) => ActiveTab?.InsertText(Metadata.TwoPartName(t.Schema, t.Table));
    void IOrganizerHost.CopyName(OrganizerTable t) => ClipboardText.Copy(Metadata.TwoPartName(t.Schema, t.Table));

    /// <summary>
    /// Puts the tables into Visual Query, for each connected server (refer to <see cref="AddToVisualQueryAsync"/>). If no
    /// server is connected and all tables are on one server, the method offers to connect it first. If not, it asks,
    /// and then it does not include
    /// the tables on servers that are not connected.
    /// </summary>
    void IOrganizerHost.OpenInVisualQuery(string what, IReadOnlyList<OrganizerTable> tables) => Surface(OpenInVisualQueryAsync(what, tables));

    private async Task OpenInVisualQueryAsync(string what, IReadOnlyList<OrganizerTable> tables)
    {
        var (open, leftOut) = OrganizerRules.SplitByServer(tables, SessionFor);
        var offline = leftOut.Select(t => t.Server).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (open.Count == 0)
        {
            if (offline.Count != 1 || EnsureSession(offline[0], what) == null) return;
            (open, leftOut) = OrganizerRules.SplitByServer(tables, SessionFor);
            if (open.Count == 0) return;
        }

        if (leftOut.Count > 0 || open.Count > 1)
        {
            var lines = new List<string>();
            if (open.Count > 1)
                lines.Add($"The tables come from {open.Count} servers, so each opens in its own Visual Query: " +
                          string.Join(", ", open.Select(g => $"{g.Session.Server} ({g.Tables.Count})")) + ".");
            if (leftOut.Count > 0)
                lines.Add("Left out, because their server isn't connected: " +
                          string.Join(", ", leftOut.Select(t => $"{t.Display} ({t.Server})")) + ".");
            if (!ThemedDialog.Confirm(this, DialogKind.Question, $"Open {what} in Visual Query?",
                    string.Join("\n\n", lines), open.Count > 1 ? $"Open {open.Count} Visual Queries" : "Open"))
                return;
        }

        foreach (var (session, group) in open)
            await AddToVisualQueryAsync(group.Select(t => ExplorerBuilder.TableNode(session, t.Database, t.Schema, t.Table)).ToList());
    }

    // ───────────────────────────── sessions ─────────────────────────────

    /// <summary>The open session for a server (the first session, if more than one login is open).</summary>
    private ServerSession? SessionFor(string server) =>
        _sessions.FirstOrDefault(s => OrganizerRules.SameServer(s.Server, server));

    /// <summary>
    /// The session of the server. If the server is not connected, the method offers to connect it (with its favourite,
    /// if there is one).
    /// </summary>
    private ServerSession? EnsureSession(string server, string what)
    {
        if (SessionFor(server) is { } open) return open;
        if (!ThemedDialog.Confirm(this, DialogKind.Question, $"Connect to {server}?",
                $"{what} is on {server}, which isn't connected.", "Connect…"))
            return null;
        return Connect(server);
    }

    // ───────────────────────────── not connected / not found ─────────────────────────────

    /// <summary>The refresh button in the organizer view. It reads the table lists again and checks all items again.</summary>
    private void RefreshOrganizer()
    {
        foreach (var session in _sessions) SqlCatalog.Forget(session); // raises Changed → the app calculates the states again
        RefreshOrganizerStates();
    }

    private void RefreshOrganizerStates() => Surface(RefreshOrganizerStatesAsync());

    /// <summary>
    /// The "not connected" or "not found" state for each item, from the open sessions and the autocomplete catalog (the same
    /// table-list query that autocomplete runs, and no other query). The app loads the list of each database one time,
    /// all at the same time.
    /// It uses a snapshot. Thus, edits made during the check have no effect. If a newer check started during the check,
    /// the newer check wins.
    /// </summary>
    private async Task RefreshOrganizerStatesAsync()
    {
        var run = ++_stateRun;
        var items = AllOrganizerTables(_organizer.Folders).Select(t => (Table: t, Session: SessionFor(t.Server))).ToList();

        var lists = new Dictionary<(ServerSession, string), Task<List<Metadata.ObjectInfo>?>>();
        foreach (var (table, session) in items)
            if (session != null) lists.TryAdd((session, table.Database.ToLowerInvariant()), SqlCatalog.KnownObjectsAsync(session, table.Database));
        await Task.WhenAll(lists.Values);

        if (run != _stateRun) return;
        OrganizerPane.SetStates(items.ToDictionary(i => i.Table, i => OrganizerRules.StateOf(
            i.Session != null,
            i.Session == null ? null : lists[(i.Session, i.Table.Database.ToLowerInvariant())].Result,
            i.Table.Schema, i.Table.Table)));
    }

    private static IEnumerable<OrganizerTable> AllOrganizerTables(IEnumerable<OrganizerFolder> folders) =>
        folders.SelectMany(f => f.Tables.Concat(AllOrganizerTables(f.Folders)));

    // ───────────────────────────── Show in Servers view ─────────────────────────────

    private async Task ShowInServersAsync(ServerSession session, OrganizerTable t)
    {
        ServersViewButton.IsChecked = true;
        if (FilterBox.Text.Length > 0) FilterBox.Text = ""; // the filter can hide the table

        var path = _roots.FirstOrDefault(r => r.Session == session) is { } root
            ? await ExplorerPath.FindTableAsync(root, t.Database, t.Schema, t.Table)
            : null;
        if (path == null)
        {
            ThemedDialog.Notify(this, DialogKind.Info, $"Couldn't find {t.Display} in the Servers view",
                "It may have been renamed or dropped, or your login can't see it.");
            return;
        }

        path[^1].IsSelected = true;
        if (VisualTree.Realize(Explorer, path) is { } item)
        {
            item.IsSelected = true;
            item.BringIntoView();
            item.Focus();
        }
    }
}
