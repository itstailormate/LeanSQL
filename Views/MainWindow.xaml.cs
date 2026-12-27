using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Explorer;
using LeanSQL.Services;
using LeanSQL.Views.Analysis;
using LeanSQL.Services.Plans;
using Microsoft.Win32;

namespace LeanSQL.Views;

public partial class MainWindow : Window
{
    private readonly FavouritesStore _favourites = new();
    private readonly ObservableCollection<ExplorerNode> _roots = new();
    private readonly List<ServerSession> _sessions = new();
    private bool _syncingDatabaseCombo;

    public MainWindow()
    {
        InitializeComponent();
        Theme.Attach(this);
        Explorer.ItemsSource = _roots;
        SyncThemeSwitch();
        UpdateChrome();
        ExecuteButton.Run += ExecuteButton_Run;
        ShowShortcuts();
        InitOrganizer();
        InitRecovery();
        var events = new Subscriptions()
            .OnShortcutsChanged(OnShortcutsChanged)
            .OnThemeChanged((_, _) => SyncThemeSwitch())
            .OnCatalogChanged((_, _) => RefreshOrganizerStates()) // a refresh or a DROP can make an item "not found"
            .OnSettingsSaved((_, _) => UpdateFilterRow())
            .OnSettingsSaved((_, _) => SaveRecoveryCopy()); // the user can switch the history on or off
        Closed += (_, _) => events.Dispose();
    }

    private void OnShortcutsChanged(object? sender, EventArgs e) => ShowShortcuts();

    private IDocumentTab? ActiveDocument => (Tabs.SelectedItem as TabItem)?.Content as IDocumentTab;
    private QueryTab? ActiveTab => ActiveDocument as QueryTab;
    private IRunnableTab? ActiveRunnable => ActiveDocument as IRunnableTab;
    private ExplorerNode? SelectedNode => Explorer.SelectedItem as ExplorerNode;

    private List<(TabItem Item, IDocumentTab Doc)> AllTabs() =>
        Tabs.Items.OfType<TabItem>().Where(i => i.Content is IDocumentTab).Select(i => (i, (IDocumentTab)i.Content)).ToList();

    /// <summary>A tab has work that is lost if the app closes now.</summary>
    internal bool HasUnsavedWork => AllTabs().Any(t => t.Doc.HasUnsavedWork);

    /// <summary>The server for a new query or an opened file: the current tab, then the explorer selection, then any server.</summary>
    private ServerSession? PreferredSession => ActiveDocument?.Session ?? SelectedNode?.Session ?? _sessions.FirstOrDefault();

    /// <summary>The database where a new query for <paramref name="session"/> starts.</summary>
    private string? PreferredDatabase(ServerSession session) => StartDatabase.For(session,
        ActiveRunnable is { } tab ? (tab.Session, tab is QueryBuilderTab { IsEmpty: true } ? null : tab.Database) : null,
        SelectedNode is { Session: { } server } node ? (server, node.Database) : null);

    // ───────────────────────────── connecting ─────────────────────────────

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        TellSettingsProblem();
        if (_sessions.Count == 0) Connect();
    }

    /// <summary>The app could not read the settings. The user must know it, because the history is off now.</summary>
    private void TellSettingsProblem()
    {
        if (App.Settings.File == SettingsFile.Read) return;
        ThemedDialog.Notify(this, DialogKind.Warning, "Couldn't read your settings",
            "LeanSQL uses the default settings, and the history is off. " + (App.Settings.File == SettingsFile.Damaged
                ? "Your old settings are in settings.json.bad."
                : "Changes to the settings aren't saved until you restart LeanSQL."));
    }

    private void Connect_Click(object sender, RoutedEventArgs e) => Connect();

    /// <summary>
    /// Shows the connect dialog. If the connection is successful, it adds the server to the explorer and opens a query.
    /// The app never connects
    /// a server two times with the same login. It refreshes the open connection.
    /// </summary>
    /// <param name="server">Fills in the dialog (and selects a matching favourite). It also means "do not open a query tab".</param>
    /// <returns>The new session or the session used again, or null if the user cancelled the dialog.</returns>
    private ServerSession? Connect(string? server = null)
    {
        var dlg = new ConnectWindow(_favourites, _sessions, server) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Session is not { } session) return null;
        if (dlg.Reused)
        {
            _ = RefreshConnectionAsync(session, dlg.RequestedDatabase, openTab: server == null); // the organizer opens its own tab
            return session;
        }

        _sessions.Add(session);
        var node = ExplorerBuilder.Server(session);
        node.ApplyFilter(FilterBox.Text.Trim());
        _roots.Add(node);
        node.IsExpanded = true;                                            // the app creates the server children synchronously
        if (node.Children.FirstOrDefault() is { } databases) databases.IsExpanded = true;
        RefreshOrganizerStates();

        var recovered = OpenRecovered(session);
        if (server == null && !recovered) OpenTab(session, session.Profile.Database); // the organizer opens its own tab
        return session;
    }

    /// <summary>
    /// Checks that the open connection still operates, loads its databases and explorer tree again, and tells the
    /// result. A new query opens if the user asked for a database that is not the one of the active tab.
    /// </summary>
    private async Task RefreshConnectionAsync(ServerSession session, string requested, bool openTab)
    {
        var root = _roots.FirstOrDefault(r => r.Session == session);
        if (root != null)
        {
            root.IsExpanded = true;
            root.IsSelected = true;
        }
        StatusText.Text = $"Refreshing the connection to {session.Server}…";
        try
        {
            await session.ConnectAsync();
            if (root?.Children.FirstOrDefault(c => c.Kind == NodeKind.Folder && c.Name == ExplorerPath.Databases) is { } databases)
            {
                databases.IsExpanded = true;
                await databases.RefreshAsync();
            }
        }
        catch (Exception ex)
        {
            UpdateChrome();
            ThemedDialog.Notify(this, DialogKind.Warning, $"Couldn't refresh the connection to {session.Server}", ex.Message);
            return;
        }

        var active = ActiveRunnable is { } tab && tab.Session == session ? tab.Database : null;
        var newQuery = StartDatabase.AfterReconnect(openTab, requested, session.Profile.Database, AllTabs().Any(t => t.Doc.Session == session), active);
        if (newQuery != null) OpenTab(session, newQuery);
        UpdateChrome();
        ThemedDialog.Notify(this, DialogKind.Info, $"Already connected to {session.Server}",
            $"You're already connected to {session.Server} as {session.UserLabel}, so LeanSQL refreshed that connection " +
            "instead of opening a second one: the database list and the object explorer are up to date." +
            (newQuery is { Length: > 0 } ? $" A new query is open in {newQuery}." : ""));
        OpenRecovered(session); // the user can have clicked Later before
    }

    private void Disconnect(ServerSession session)
    {
        foreach (var (item, _) in AllTabs().Where(t => t.Doc.Session == session))
        {
            Tabs.SelectedItem = item;
            if (!CloseTab(item)) return;
        }

        CloseAnalysisWindows(session);
        CloseJsonWriters(session);
        _sessions.Remove(session);
        foreach (var root in _roots.Where(r => r.Session == session).ToList()) _roots.Remove(root);
        UpdateChrome();
        RefreshOrganizerStates();
    }

    // ───────────────────────────── tabs ─────────────────────────────

    private QueryTab OpenTab(ServerSession session, string? database, string? text = null, SavedFile? file = null, int? number = null)
    {
        var tab = new QueryTab(session, database, text, file, number);
        WatchForRecovery(tab);
        tab.CaretMoved += (_, _) =>
        {
            if (ReferenceEquals(tab, ActiveTab)) CaretText.Text = $"Ln {tab.CaretLine}, Col {tab.CaretColumn}";
        };
        AddDocument(tab);
        return tab;
    }

    private QueryBuilderTab OpenBuilder(ServerSession session, Query? query = null)
    {
        var tab = new QueryBuilderTab(session, query);
        tab.QueryRequested += (_, request) => OpenTab(session, request.Database, request.Sql);
        tab.VisualQueryRequested += (_, own) => OpenBuilder(session, own);
        tab.UseInQueryRequested += (_, _) => UseInAnotherQuery(tab);
        tab.BringInRequested += (_, _) => BringInQuery(tab);
        AddDocument(tab);
        return tab;
    }

    /// <summary>The current Visual Query of the user, if it is for this server. If not, a new one.</summary>
    private QueryBuilderTab BuilderFor(ServerSession session) =>
        ActiveDocument as QueryBuilderTab is { } active && active.Session == session ? active : OpenBuilder(session);

    /// <summary>
    /// All "add to Visual Query" actions (Servers view, Ctrl+click selections, the Table Organizer). The tables, all from one server,
    /// go one after the other into <see cref="BuilderFor"/> that server.
    /// </summary>
    private async Task AddToVisualQueryAsync(IReadOnlyList<ExplorerNode> tables)
    {
        if (tables.Count == 0) return;
        var builder = BuilderFor(tables[0].Session);
        foreach (var t in tables) await builder.AddTableAsync(t);
    }

    /// <summary>
    /// Starts work that the UI does not wait for. If the work fails, the method shows the failure. (The exception of a discarded task
    /// is lost.)
    /// </summary>
    private async void Surface(Task work)
    {
        try { await work; }
        catch (Exception ex) { ThemedDialog.Notify(this, DialogKind.Error, "Something went wrong", ex.Message); }
    }

    private void OpenAnalyzer(ExplorerNode table)
    {
        var tab = new AnalyzerTab(table.Session, table.Database!, table.Schema!, table.ObjectName!);
        tab.QueryRequested += (_, sql) => _ = OpenTab(table.Session, table.Database, sql).ExecuteAsync();
        AddDocument(tab);
    }

    /// <summary>A login, user or role in its own tab. There is one tab for each principal: an open tab comes to the front.</summary>
    private void OpenSecurity(ExplorerNode principal)
    {
        var tab = new SecurityTab(principal);
        if (AllTabs().FirstOrDefault(t => t.Doc is SecurityTab && t.Doc.Session == principal.Session && t.Doc.Header == tab.Header &&
                                          t.Doc.HeaderToolTip == tab.HeaderToolTip) is { Item: { } open })
        {
            tab.Dispose();
            Tabs.SelectedItem = open;
            return;
        }
        tab.QueryRequested += (_, sql) => OpenTab(principal.Session, principal.Database, sql);
        AddDocument(tab);
    }

    private void Explorer_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedNode is { IsPrincipal: true } node) OpenSecurity(node);
    }

    /// <summary>Puts a document in a new tab (with its close button) and selects it.</summary>
    private void AddDocument(IDocumentTab doc)
    {
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var close = new Button
        {
            Content = "✕",
            Padding = new Thickness(4, 0, 4, 0),
            MinHeight = 0,
            MinWidth = 0,
            Margin = new Thickness(8, 0, 0, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 11,
            ToolTip = "Close"
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Children = { title, close } };
        var item = new TabItem { Header = header, Content = doc };

        void RefreshHeader()
        {
            title.Text = doc.Header;
            header.ToolTip = doc.HeaderToolTip;
        }

        close.Click += (_, _) => CloseTab(item);
        close.ToolTipOpening += (_, _) => close.ToolTip = KeyBindings.Tip("Close", AppCommand.CloseTab); // the user can change the shortcut
        doc.StateChanged += (_, _) =>
        {
            RefreshHeader();
            if (ReferenceEquals(doc, ActiveDocument)) UpdateChrome();
        };
        if (doc is IRunnableTab runnable)
        {
            runnable.Results.RunFinished += (_, _) => NotifyFinished(runnable, item);
            runnable.Results.QueryRequested += (_, sql) => OpenTab(runnable.Session, runnable.Database, sql); // for example, a missing index from the plan
            ListenForJsonQuery(runnable.Results, runnable.Session);
            runnable.Results.TabTitle = () => runnable.Title; // the name of its runs on the Client statistics board and in the history
            LetRename(header, runnable);
        }

        RefreshHeader();
        Tabs.Items.Add(item);
        Tabs.SelectedItem = item;
        UpdateChrome();
    }

    /// <summary>
    /// A double-click on the header, or Rename… in its menu. The two are on the header and not on the TabItem, because a TabItem also gets
    /// the clicks in the content of its tab.
    /// </summary>
    private void LetRename(FrameworkElement header, IRunnableTab tab)
    {
        void Rename()
        {
            var name = ThemedDialog.AskText(this, "Rename tab",
                "This changes only the name on the tab, never a saved file. Leave it empty to get the original name back.",
                tab.Title, TabName.MaxLength);
            if (name != null) tab.Rename(name);
        }

        var item = new MenuItem { Header = "Rename…" };
        item.Click += (_, _) => Rename();
        header.ContextMenu = new ContextMenu { Items = { item } };
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            e.Handled = true;
            Rename();
        };
    }

    /// <summary>
    /// "Query finished" as a Windows notification, as set in Settings. By default, only if you look at
    /// a different item (a different app, or a different tab). A click on it brings the tab to the front.
    /// </summary>
    private void NotifyFinished(IRunnableTab tab, TabItem item)
    {
        var inFront = IsActive && ReferenceEquals(Tabs.SelectedItem, item);
        if (App.Settings.NotifyWhenDone == NotifyMode.Never || (App.Settings.NotifyWhenDone == NotifyMode.InBackground && inFront)) return;

        var rows = tab.Results.LastRowCount is long n ? ResultText.RowCount(n) : "no rows";
        var time = tab.Results.LastElapsed is TimeSpan t ? PlanFormat.Time(t) : "";
        var title = tab.Results.LastRunFailed ? $"{tab.Header} finished with errors" : $"{tab.Header} finished";
        Notifier.Show(title, $"{rows} · {time} · {tab.Session.Server} · {tab.Database}", tab.Results.LastRunFailed, () =>
        {
            BringToFront();
            if (Tabs.Items.Contains(item)) Tabs.SelectedItem = item;
        });
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Closes a tab, but not if the user cancels. Returns true if the tab closed.</summary>
    private bool CloseTab(TabItem item)
    {
        if (item.Content is not IDocumentTab doc || !doc.ConfirmClose()) return false;
        RemoveTab(item, doc);
        return true;
    }

    /// <summary>Closes a tab without a question.</summary>
    private void RemoveTab(TabItem item, IDocumentTab doc)
    {
        doc.Dispose();
        Tabs.Items.Remove(item);
        SaveRecoveryCopy(); // "Don't save": the copy goes too
        UpdateChrome();
    }

    private void NewQuery()
    {
        if (PreferredSession is { } session) OpenTab(session, PreferredDatabase(session));
        else Connect();
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged bubbles up from grids and result tabs in each query. Ignore these events.
        if (ReferenceEquals(e.OriginalSource, Tabs)) UpdateChrome();
    }

    /// <summary>Makes the toolbar and the status bar agree with the active tab.</summary>
    private void UpdateChrome()
    {
        var tab = ActiveTab;
        var runnable = ActiveRunnable;
        EmptyHint.Visibility = Tabs.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var idle = runnable is { Results: { IsRunning: false, ChangingTo: null } };
        ExecuteButton.IsEnabled = idle;
        ExecuteFrame.State = runnable?.Results.RunState ?? RunState.Idle;
        CancelButton.IsEnabled = runnable is { Results.IsRunning: true };
        SaveButton.IsEnabled = ActiveDocument is ISavableTab;
        DatabaseCombo.IsEnabled = idle;

        _syncingDatabaseCombo = true;
        if (!ReferenceEquals(DatabaseCombo.ItemsSource, runnable?.Session.DatabaseNames))
            DatabaseCombo.ItemsSource = runnable?.Session.DatabaseNames;
        // USE salesdb is correct for SalesDb, but the box finds only the exact name.
        var names = runnable?.Session.DatabaseNames;
        var database = runnable?.Results.ChangingTo ?? runnable?.Database;
        DatabaseCombo.SelectedItem = names?.FirstOrDefault(n => n == database) ?? names?.FirstOrDefault(n => n.IsSameName(database));
        _syncingDatabaseCombo = false;

        if (runnable == null)
        {
            // No tab, or a tab that does not run SQL (for example, a table analysis).
            var doc = ActiveDocument;
            Title = doc == null ? "LeanSQL" : $"{doc.Header} — {doc.Session.Server} — LeanSQL";
            StatusText.Text = _sessions.Count == 0 ? "Not connected" : "Ready";
            StatusDot.SetResourceReference(Shape.FillProperty, _sessions.Count == 0 ? "Lean.MutedBrush" : "Lean.GoodBrush");
            ConnectionText.Text = doc == null ? "" : $"{doc.Session.Server} · {doc.Session.UserLabel}";
            RowsText.Text = ElapsedText.Text = CaretText.Text = "";
            return;
        }

        Title = $"{(tab?.Title ?? runnable.Header)} — {runnable.Session.Server} — LeanSQL";
        StatusText.Text = runnable.Results.ChangingTo != null ? "Changing the database…"
            : runnable.Results.StatusText + (runnable.Results.HasOpenTransaction ? " · open transaction" : "");
        StatusDot.SetResourceReference(Shape.FillProperty,
            runnable.Results.IsRunning ? "Lean.BusyBrush" : runnable.Results.LastRunFailed ? "Lean.ErrorBrush" : "Lean.GoodBrush");
        ConnectionText.Text = $"{runnable.Session.Server} · {runnable.Database} · {runnable.Session.UserLabel}";
        RowsText.Text = runnable.Results.LastRowCount is long rows ? ResultText.RowCount(rows) : "";
        ElapsedText.Text = runnable.Results.LastElapsed is TimeSpan t ? PlanFormat.Clock(t) : "";
        CaretText.Text = tab != null ? $"Ln {tab.CaretLine}, Col {tab.CaretColumn}" : "";
    }

    private async void DatabaseCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingDatabaseCombo || ActiveRunnable is not { } tab || DatabaseCombo.SelectedItem is not string db) return;
        await tab.ChangeDatabaseAsync(db);
    }

    /// <summary>If the focus stays in the box, the next letter that the user types selects a different database.</summary>
    private void DatabaseCombo_DropDownClosed(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ActiveRunnable?.FocusContent());

    /// <summary>The wheel changes a closed box too. Nobody expects that here.</summary>
    private void DatabaseCombo_PreviewMouseWheel(object sender, MouseWheelEventArgs e) => e.Handled = !DatabaseCombo.IsDropDownOpen;

    // ───────────────────────────── toolbar ─────────────────────────────

    private void NewQuery_Click(object sender, RoutedEventArgs e) => NewQuery();

    private void NewBuilder_Click(object sender, RoutedEventArgs e)
    {
        if (PreferredSession is { } session) OpenBuilder(session);
        else Connect();
    }

    private void OpenInBuilder_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveTab is not { } tab)
        {
            ThemedDialog.Notify(this, DialogKind.Info, "Open in Visual Query",
                "Switch to a query tab with a SELECT first. The selection is opened, or the statement at the cursor.");
            return;
        }

        Surface(OpenInVisualQueryAsync(tab));
    }

    private async Task OpenInVisualQueryAsync(QueryTab tab)
    {
        if (await ImportForBuilderAsync(this, tab.Session, tab.Database, tab.BuilderSource) is { } result) ShowInBuilder(tab.Session, result);
    }

    /// <summary>Reads a SELECT for Visual Query. If Visual Query cannot open it, shows the reason and returns null.</summary>
    /// <param name="sql">Gives the SQL. It can throw an <see cref="ImportException"/> with a reason for the user.</param>
    private static async Task<ImportResult?> ImportForBuilderAsync(Window owner, ServerSession session, string database, Func<ScriptQuery> sql)
    {
        string problem;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            return await SqlImport.ImportAsync(sql(), database, BuilderCatalog.ColumnsOf(session));
        }
        catch (ImportException ex)
        {
            problem = ex.Message;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        ThemedDialog.Notify(owner, DialogKind.Warning, "Can't open this in Visual Query", problem);
        return null;
    }

    /// <summary>Opens an imported query in a new tab, and tells the user what is kept as written.</summary>
    private void ShowInBuilder(ServerSession session, ImportResult result)
    {
        OpenBuilder(session, result.Query);
        if (result.Notes.Count == 0 && result.LeftOut.Count == 0) return;
        ThemedDialog.Notify(this, result.LeftOut.Count == 0 ? DialogKind.Info : DialogKind.Warning, "Opened in Visual Query",
            string.Join("\n\n", new[]
            {
                Bullets("Everything else is editable visually. These parts are kept as written, so the SQL still means the same:", result.Notes),
                Bullets("A Visual Query can't hold these statements of your script. Without them, the result can be different:", result.LeftOut)
            }.OfType<string>()));
    }

    /// <summary>A heading with a list below it. Null if the list is empty.</summary>
    private static string? Bullets(string heading, IReadOnlyList<string> items)
    {
        const int shown = 12;
        if (items.Count == 0) return null;
        var more = items.Count > shown ? $"\n…and {items.Count - shown} more." : "";
        return $"{heading}\n\n{string.Join("\n", items.Take(shown).Select(i => "• " + i))}{more}";
    }

    private async void ExecuteButton_Run(object? sender, RunMode mode) { if (ActiveRunnable is { } t) await t.ExecuteAsync(mode); }
    private void Cancel_Click(object sender, RoutedEventArgs e) => ActiveRunnable?.Results.Cancel();
    private void Save_Click(object sender, RoutedEventArgs e) => (ActiveDocument as ISavableTab)?.Save(saveAs: false);
    private void Open_Click(object sender, RoutedEventArgs e) => OpenFiles();

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = MenuButton.ContextMenu!;
        menu.PlacementTarget = MenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => 
        new SettingsWindow(new SavedData(_favourites, _organizer)) { Owner = this }.ShowDialog();
    private void Documentation_Click(object sender, RoutedEventArgs e) => OpenDocumentation();
    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    /// <param name="section">The section where the documentation opens. Null: the first page.</param>
    private void OpenDocumentation(string? section = null)
    {
        try
        {
            Documentation.Open(section);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ThemedDialog.Notify(this, DialogKind.Warning, "Can't open the documentation", ex.Message);
        }
    }

    private void LightModeSwitch_Click(object sender, RoutedEventArgs e)
    {
        var kind = LightModeSwitch.IsChecked == true ? ThemeKind.Light : ThemeKind.Dark;
        Theme.Apply(kind);
        App.Settings.Theme = kind;
        App.Settings.Save();
    }

    /// <summary>The switch is on in light mode. Its label shows the mode that a click changes to.</summary>
    private void SyncThemeSwitch()
    {
        var light = Theme.Current == ThemeKind.Light;
        LightModeSwitch.IsChecked = light;
        LightModeSwitch.Content = light ? "Dark mode" : "Light mode";
        LightModeSwitch.ToolTip = light ? "Switch to dark mode" : "Switch to light mode";
    }

    private void OpenFiles()
    {
        var dlg = new OpenFileDialog { Filter = "SQL files (*.sql)|*.sql|All files (*.*)|*.*", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;

        if (_sessions.Count == 0) Connect();
        if (PreferredSession is not { } session) return;

        var converted = new List<string>();
        foreach (var path in dlg.FileNames)
        {
            var name = System.IO.Path.GetFileName(path);
            try
            {
                var (file, text, codePage) = SqlFile.Read(path);
                OpenTab(session, PreferredDatabase(session), text, file);
                if (codePage != null) converted.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ThemedDialog.Notify(this, DialogKind.Warning, $"Couldn't open {name}", ex.Message);
            }
        }
        NotifyConverted(converted);
    }

    /// <summary>One message for all files that are not Unicode.</summary>
    private void NotifyConverted(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return;
        var page = SqlFile.WindowsCodePage.CodePage;
        ThemedDialog.Notify(this, DialogKind.Info, $"Opened with code page {page}", names.Count == 1
            ? $"{names[0]} isn't UTF-8. LeanSQL read it with code page {page}. Save writes it as UTF-8."
            : Bullets($"These files aren't UTF-8. LeanSQL read them with code page {page}. Save writes them as UTF-8.", names)!);
    }

    /// <summary>
    /// The commands of the window, by their shortcuts (you can change them). Editor and grid commands are in those
    /// classes.
    /// </summary>
    private Dictionary<AppCommand, Action> WindowCommands()
    {
        var commands = OtherWindowCommands();
        foreach (var choice in RunModes.Choices) commands[choice.Command] = () => _ = ActiveRunnable?.ExecuteAsync(choice.Mode);
        return commands;
    }

    private Dictionary<AppCommand, Action> OtherWindowCommands() => new()
    {
        [AppCommand.ExecuteBlock] = () => (ActiveDocument as QueryBuilderTab)?.ExecuteBlock(),
        [AppCommand.Cancel] = () => ActiveRunnable?.Results.Cancel(),
        [AppCommand.ToggleResults] = () => ActiveRunnable?.ToggleResults(),
        [AppCommand.NewQuery] = NewQuery,
        [AppCommand.NewConnection] = () => Connect(),
        [AppCommand.NewVisualQuery] = () => NewBuilder_Click(this, new RoutedEventArgs()),
        [AppCommand.OpenInVisualQuery] = () => OpenInBuilder_Click(this, new RoutedEventArgs()),
        [AppCommand.OpenFile] = OpenFiles,
        [AppCommand.Save] = () => (ActiveDocument as ISavableTab)?.Save(saveAs: false),
        [AppCommand.SaveAs] = () => (ActiveDocument as ISavableTab)?.Save(saveAs: true),
        [AppCommand.CloseTab] = () => { if (Tabs.SelectedItem is TabItem item) CloseTab(item); },
        [AppCommand.History] = ShowHistory,
        [AppCommand.Documentation] = () => OpenDocumentation()
    };

    private Dictionary<AppCommand, Action>? _windowCommands;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        foreach (var (command, run) in _windowCommands ??= WindowCommands())
        {
            if (!KeyBindings.Matches(command, e)) continue;
            run();
            e.Handled = true;
            return;
        }
    }

    /// <summary>Toolbar tooltips show the current shortcuts (you can change them in Settings).</summary>
    private void ShowShortcuts()
    {
        CancelButton.ToolTip = KeyBindings.Tip("Cancel the running query", AppCommand.Cancel);
        NewQueryButton.ToolTip = KeyBindings.Tip("New query", AppCommand.NewQuery);
        NewVisualQueryButton.ToolTip = KeyBindings.Tip("New Visual Query: build a query by dragging tables in from the explorer", AppCommand.NewVisualQuery);
        OpenInBuilderButton.ToolTip = KeyBindings.Tip("Open the SELECT in this query tab in Visual Query (the selection, or the statement at the cursor)", AppCommand.OpenInVisualQuery);
        OpenButton.ToolTip = KeyBindings.Tip("Open a .sql file", AppCommand.OpenFile);
        SaveButton.ToolTip = KeyBindings.Tip("Save", AppCommand.Save) + " · " + KeyBindings.Tip("Save as", AppCommand.SaveAs);
        ConnectButton.ToolTip = KeyBindings.Tip("Connect to a server", AppCommand.NewConnection);
        HistoryItem.InputGestureText = KeyBindings.Text(AppCommand.History);
        DocumentationItem.InputGestureText = KeyBindings.Text(AppCommand.Documentation);
        EmptyHintText.Text = KeyBindings.Text(AppCommand.NewQuery) is { Length: > 0 } key
            ? $"Connect to a server, or press {key} for a new query."
            : "Connect to a server, or start a new query.";
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        // Each tab closes immediately after the user answers (the same as Disconnect). "Keep open" on one tab stops the close at that tab.
        // The tabs that the user already answered (Don't save, Close) stay closed. They do not come back.
        foreach (var (item, _) in AllTabs())
        {
            Tabs.SelectedItem = item;
            if (!CloseTab(item)) { e.Cancel = true; return; }
        }
        CloseAnalysisWindows();
        CloseJsonWriters();
        CloseHistory();
        EndRecovery();
    }

    // ───────────────────────────── explorer ─────────────────────────────

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var filter = FilterBox.Text.Trim();
        foreach (var root in _roots) root.ApplyFilter(filter);
        OrganizerPane.ApplyFilter(OrganizerFilterText);
    }

    private async void RefreshNode_Click(object sender, RoutedEventArgs e)
    {
        if (OrganizerPane.IsVisible) { RefreshOrganizer(); return; }
        if (SelectedNode is { } node) await node.RefreshAsync();
    }

    // You can drag tables and views onto a Visual Query canvas or the editor. You can drag tables and columns into the Table Organizer.
    private Point? _explorerPress;

    private void Explorer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (PickWithCtrl(e)) { e.Handled = true; _explorerPress = null; return; } // Ctrl+click: select more than one table
        _explorerPress = e.GetPosition(Explorer);
    }

    private void Explorer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_explorerPress is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var moved = e.GetPosition(Explorer) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _explorerPress = null;

        if (VisualTree.ItemAt<ExplorerNode>(e.OriginalSource) is { Kind: NodeKind.Table or NodeKind.View or NodeKind.Column } node)
            DragDrop.DoDragDrop(Explorer, new DataObject(typeof(ExplorerNode), node), DragDropEffects.Copy);
    }

    private void Explorer_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // A right-click selects the item below the mouse. Thus, the context menu operates on it.
        if (VisualTree.ContainerAt(e.OriginalSource) is { } item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void Explorer_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Explorer.ContextMenu!;
        menu.Items.Clear();
        if (SelectedNode is not { } node) { e.Handled = true; return; }
        if (FillPickedMenu(menu, node)) return; // more than one table selected with Ctrl+click

        void Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }

        // Columns use the bare name. All other items use the schema-qualified name.
        var reference = node.Kind == NodeKind.Column ? Metadata.Quote(node.Name) : node.QualifiedName;

        switch (node.Kind)
        {
            case NodeKind.Server:
                Add("New query", () => OpenTab(node.Session, null));
                Add("Refresh", () => _ = node.RefreshAsync());
                menu.Items.Add(new Separator());
                Add("Disconnect", () => Disconnect(node.Session));
                break;

            case NodeKind.Database:
                Add("New query", () => OpenTab(node.Session, node.Database));
                if (!node.IsOffline)
                {
                    Add("Analyze database…", () => OpenAnalysis(node, AnalysisTab.Overview));
                    Add("Database schema map…", () => OpenAnalysis(node, AnalysisTab.SchemaMap));
                }
                Add("Refresh", () => _ = node.RefreshAsync());
                break;

            case NodeKind.Folder:
                Add("Refresh", () => _ = node.RefreshAsync());
                break;

            case NodeKind.Table or NodeKind.View:
                if (node.Kind == NodeKind.Table) Add("Analyze table", () => OpenAnalyzer(node));
                Add("Add to Visual Query", () => Surface(AddToVisualQueryAsync(new[] { node })));
                Add("Select top 1000 rows", () =>
                    _ = OpenTab(node.Session, node.Database, Metadata.SelectTop(node.Schema!, node.ObjectName!)).ExecuteAsync());
                Add("Refresh columns", () => _ = node.RefreshAsync());
                break;

            case NodeKind.Login or NodeKind.ServerRole or NodeKind.User or NodeKind.DatabaseRole:
                Add("Open", () => OpenSecurity(node));
                break;

            case NodeKind.Procedure:
                Add("Script EXEC in new query", () => OpenTab(node.Session, node.Database, $"EXEC {reference};\n"));
                break;
        }

        if (AddToOrganizerMenu(node) is { } organizer)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(organizer);
        }

        if (node.Kind is NodeKind.Table or NodeKind.View or NodeKind.Procedure or NodeKind.Function or NodeKind.Column)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            Add("Insert name into query", () => ActiveTab?.InsertText(reference));
            Add("Copy name", () => ClipboardText.Copy(reference));
        }

        if (menu.Items.Count == 0) e.Handled = true;
    }
}
