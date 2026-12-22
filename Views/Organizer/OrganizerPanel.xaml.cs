using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Views.Organizer;

/// <summary>
/// The Table Organizer view of the object explorer: the folders of tables of the user. Edits go directly to the
/// <see cref="OrganizerStore"/>. All requests that need a server, a tab or the Servers view go to the <see cref="IOrganizerHost"/>.
/// OrganizerPanel.DragDrop.cs contains the drag and drop.
/// </summary>
public partial class OrganizerPanel : UserControl
{
    private readonly ObservableCollection<FolderItem> _roots = new();
    private OrganizerStore? _store;
    private IOrganizerHost? _host;

    // The state of the view, kept by the stored folders and tables. (They stay after the app builds the rows again after each edit.)
    private readonly HashSet<Guid> _expanded = new();
    private IReadOnlyDictionary<OrganizerTable, ItemState> _states = new Dictionary<OrganizerTable, ItemState>();
    private readonly PickSet<OrganizerTable> _picked;
    private string _filter = "";

    // The current rows, by the item that they show.
    private readonly Dictionary<OrganizerFolder, FolderItem> _folderRows = new();
    private readonly Dictionary<OrganizerTable, TableItem> _tableRows = new();

    private OrganizerItem? _menuTarget;

    public OrganizerPanel()
    {
        InitializeComponent();
        Tree.ItemsSource = _roots;
        _picked = new PickSet<OrganizerTable>((t, on) => { if (_tableRows.TryGetValue(t, out var row)) row.IsPicked = on; });
        // It has the same lifetime as the main window. Thus, the app never removes this handler.
        new Subscriptions().OnThemeChanged((_, _) => { foreach (var f in _folderRows.Values) f.RefreshColor(Theme.Current); });
    }

    public void Attach(OrganizerStore store, IOrganizerHost host)
    {
        _store = store;
        _host = host;
        store.Changed += (_, _) => Rebuild();
        Rebuild();
    }

    public void ApplyFilter(string text)
    {
        _filter = text.Trim();
        OrganizerItems.ApplyFilter(_roots, _filter);
    }

    /// <summary>The "not connected" or "not found" state. The host calculates it from the open sessions and the catalog.</summary>
    public void SetStates(IReadOnlyDictionary<OrganizerTable, ItemState> states)
    {
        _states = states;
        foreach (var (table, row) in _tableRows) row.State = states.GetValueOrDefault(table, ItemState.Ok);
    }

    /// <summary>Opens the folder and the folders around it. Thus, an item added to it from a different location is visible.</summary>
    public void Reveal(OrganizerFolder folder)
    {
        for (OrganizerFolder? f = folder; f != null; f = _store?.ParentOf(f))
        {
            _expanded.Add(f.Id);
            if (_folderRows.TryGetValue(f, out var row)) row.IsExpanded = true;
        }
    }

    /// <summary>
    /// Builds the rows again from the store, and puts back the state of the view (open folders, states, selections,
    /// filter).
    /// </summary>
    private void Rebuild()
    {
        if (_store == null) return;
        _dropRow = null;
        _roots.Clear();
        _folderRows.Clear();
        _tableRows.Clear();
        foreach (var f in OrganizerItems.Build(_store.Folders, Theme.Current, _expanded)) _roots.Add(f);
        Index(_roots);

        _picked.KeepOnly(_tableRows.ContainsKey); // tables that the edit removed are not selected now
        foreach (var (table, row) in _tableRows)
        {
            row.State = _states.GetValueOrDefault(table, ItemState.Ok);
            row.IsPicked = _picked.Contains(table);
        }
        OrganizerItems.ApplyFilter(_roots, _filter);
        EmptyHint.Visibility = _roots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Index(IEnumerable<OrganizerItem> items)
    {
        foreach (var item in items)
        {
            if (item is TableItem t) _tableRows[t.Table] = t;
            else if (item is FolderItem f)
            {
                _folderRows[f.Folder] = f;
                Index(f.Children);
            }
        }
    }

    private Window? Owner => Window.GetWindow(this);

    // ───────────────────────────── folders ─────────────────────────────

    private void NewFolder_Click(object sender, RoutedEventArgs e) => NewFolder(null);

    private void NewFolder(FolderItem? parent)
    {
        if (_store == null || FolderMenu.AskName(Owner) is not { } name) return;
        if (parent != null) _expanded.Add(parent.Folder.Id); // show the new folder at its position
        _store.AddFolder(parent?.Folder, name);
    }

    private void Rename(FolderItem folder)
    {
        if (FolderMenu.AskName(Owner, "Rename folder", "New name:", folder.Name) is { } name) _store?.Rename(folder.Folder, name);
    }

    private void RemoveFolder(FolderItem folder)
    {
        if (_store == null) return;
        var hasContent = folder.Folder.Folders.Count > 0 || folder.Folder.Tables.Count > 0;
        if (hasContent && !ThemedDialog.Confirm(Owner, DialogKind.Warning, $"Remove {folder.Name}?",
                "The folder and everything in it will be removed from the Table Organizer. Nothing changes on the server.",
                "Remove"))
            return;
        _store.Remove(folder.Folder);
    }

    // ───────────────────────────── menus ─────────────────────────────

    private void Tree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var container = VisualTree.ContainerAt(e.OriginalSource);
        _menuTarget = container?.DataContext as OrganizerItem;
        if (container == null) return;
        container.IsSelected = true;
        container.Focus();
    }

    private void Tree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Tree.ContextMenu!;
        menu.Items.Clear();
        if (_store == null || _host == null) { e.Handled = true; return; }
        var (store, host) = (_store, _host);

        void Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }

        switch (_menuTarget)
        {
            case TableItem { IsPicked: true } when _picked.Items.Count > 1:
                var picked = PickedTables();
                Add($"Add {picked.Count} tables to Visual Query", () => host.OpenInVisualQuery($"{picked.Count} tables", picked.Select(p => p.Table).ToList()));
                menu.Items.Add(FolderMenu.Build($"Move {picked.Count} tables to", store.Folders, folder =>
                {
                    _expanded.Add(folder.Id);
                    store.MoveTables(picked, folder);
                }));
                menu.Items.Add(new Separator());
                Add($"Remove {picked.Count} tables", () => store.RemoveTables(picked));
                break;

            case FolderItem folder:
                Add("Open in Visual Query", () => OpenFolder(folder.Folder));
                menu.Items.Add(new Separator());
                Add("Expand all", () => OrganizerItems.SetExpanded(new[] { folder }, true));
                Add("Collapse all", () => OrganizerItems.SetExpanded(new[] { folder }, false));
                menu.Items.Add(new Separator());
                Add("New folder inside", () => NewFolder(folder));
                Add("Rename", () => Rename(folder));
                menu.Items.Add(ColourMenu(menu, folder));
                menu.Items.Add(new Separator());
                Add("Remove…", () => RemoveFolder(folder));
                break;

            case TableItem table:
                var t = table.Table;
                Add("Select top 1000 rows", () => host.SelectTop(t));
                Add("Add to Visual Query", () => host.OpenInVisualQuery(t.Display, new[] { t }));
                Add("Show in Servers view", () => host.ShowInServers(t));
                menu.Items.Add(new Separator());
                Add("Insert name into query", () => host.InsertName(t));
                Add("Copy name", () => host.CopyName(t));
                Add("Remove", () => store.RemoveTables(new[] { table.InFolder }));
                break;

            default:
                Add("New folder", () => NewFolder(null));
                if (_roots.Count > 0)
                {
                    menu.Items.Add(new Separator());
                    Add("Expand all", () => OrganizerItems.SetExpanded(_roots, true));
                    Add("Collapse all", () => OrganizerItems.SetExpanded(_roots, false));
                }
                break;
        }
    }

    /// <summary>The tables of a folder (not of its subfolders) in Visual Query.</summary>
    private void OpenFolder(OrganizerFolder folder)
    {
        if (folder.Tables.Count == 0)
        {
            ThemedDialog.Notify(Owner, DialogKind.Info, $"{folder.Name} has no tables",
                "Open in Visual Query takes the tables in the folder itself, not in the folders inside it.");
            return;
        }
        _host?.OpenInVisualQuery(folder.Name, folder.Tables);
    }

    /// <summary>"Colour ▸" with the swatches and the hex box in it. When the user selects a colour, the menu closes.</summary>
    private MenuItem ColourMenu(ContextMenu menu, FolderItem folder)
    {
        var picker = new ColourPicker(folder.Folder.Color, Theme.Current);
        picker.ColorChosen += (_, hex) =>
        {
            menu.IsOpen = false;
            _store?.SetColor(folder.Folder, hex);
        };
        var host = new MenuItem { Header = picker, StaysOpenOnClick = true, Background = Brushes.Transparent };
        var colour = new MenuItem { Header = "Colour" };
        colour.Items.Add(host);
        return colour;
    }

    private void Tree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VisualTree.ItemAt<TableItem>(e.OriginalSource) is not { } table) return;
        e.Handled = true;
        _host?.ShowInServers(table.Table);
    }

    // ───────────────────────────── Ctrl+click ─────────────────────────────

    /// <summary>The selected tables, each with its folder.</summary>
    private IReadOnlyList<TableInFolder> PickedTables() =>
        _picked.Items.Select(t => _tableRows[t].InFolder).ToList();
}
