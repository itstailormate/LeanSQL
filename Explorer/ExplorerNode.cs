using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using LeanSQL.Services;

namespace LeanSQL.Explorer;

public enum NodeKind { Server, Folder, Database, Table, View, Procedure, Function, Column, Login, ServerRole, User, DatabaseRole, Info }

/// <summary>
/// One row in the object explorer. The app loads the children when the user expands the node for the first time.
/// This is only a model. MainWindow.xaml selects the colours and fonts from Kind, IsKey and IsError.
/// </summary>
public sealed class ExplorerNode : INotifyPropertyChanged
{
    private readonly Func<ExplorerNode, Task<IEnumerable<ExplorerNode>>>? _loader;
    private bool _loaded, _isMultiSelected, _isExpanded, _isSelected, _isVisible = true;
    private string _filter = "";
    private Task? _loadTask;

    public ExplorerNode(NodeKind kind, string name, ServerSession session,
        Func<ExplorerNode, Task<IEnumerable<ExplorerNode>>>? loader = null)
    {
        Kind = kind;
        Name = name;
        Session = session;
        _loader = loader;
        if (loader != null) Children.Add(Placeholder(session));
    }

    public NodeKind Kind { get; }
    public string Name { get; }
    public string Detail { get; init; } = "";

    /// <summary>A database that is not ONLINE (restoring, offline, …). It has no children and no database analysis.</summary>
    public bool IsOffline { get; init; }
    public ServerSession Session { get; }
    public string? Database { get; init; }
    public string? Schema { get; init; }
    public string? ObjectName { get; init; }
    /// <summary>On a column: the schema and the name of its table. Thus, a column that the user drags knows its source.</summary>
    public string? TableSchema { get; init; }
    public string? TableName { get; init; }
    public bool IsKey { get; init; }
    public bool IsError { get; init; }

    /// <summary>A login, user or role. It opens in the security tab.</summary>
    public bool IsPrincipal => Kind is NodeKind.Login or NodeKind.ServerRole or NodeKind.User or NodeKind.DatabaseRole;
    public ObservableCollection<ExplorerNode> Children { get; } = new();

    public string QualifiedName => Schema != null && ObjectName != null
        ? Metadata.TwoPartName(Schema, ObjectName)
        : Name;

    public string Icon => Kind switch
    {
        NodeKind.Server => "●",
        NodeKind.Database => "◆",
        NodeKind.Table => "▦",
        NodeKind.View => "◫",
        NodeKind.Procedure => "▷",
        NodeKind.Function => "ƒ",
        NodeKind.Column => IsKey ? "▪" : "•",
        NodeKind.Login or NodeKind.User => "◉",
        NodeKind.ServerRole or NodeKind.DatabaseRole => "◈",
        _ => ""
    };

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnChanged();
            if (value) _ = EnsureLoadedAsync();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnChanged(); } }
    }

    /// <summary>Selected with Ctrl+click, together with other tables of the same database (MainWindow.Selection.cs).</summary>
    public bool IsMultiSelected
    {
        get => _isMultiSelected;
        set { if (_isMultiSelected != value) { _isMultiSelected = value; OnChanged(); } }
    }

    public bool IsVisible
    {
        get => _isVisible;
        private set { if (_isVisible != value) { _isVisible = value; OnChanged(); } }
    }

    /// <summary>Loads the children one time. If a load runs, the callers get that same load and wait for it.</summary>
    public Task EnsureLoadedAsync()
    {
        if (_loader == null || _loaded) return Task.CompletedTask;
        if (_loadTask is { IsCompleted: false } running) return running;
        return _loadTask = LoadAsync(_loader);
    }

    private async Task LoadAsync(Func<ExplorerNode, Task<IEnumerable<ExplorerNode>>> loader)
    {
        try
        {
            var items = (await loader(this)).ToList();
            Children.Clear();
            foreach (var item in items) Children.Add(item);
            if (items.Count == 0) Children.Add(Info(Session, "(none)"));
            ApplyFilter(_filter); // children that load after the user typed a filter must obey the filter
        }
        catch (Exception ex)
        {
            Children.Clear();
            Children.Add(new ExplorerNode(NodeKind.Info, ex.Message, Session) { IsError = true });
        }
        finally
        {
            _loaded = true;
        }
    }

    public async Task RefreshAsync()
    {
        if (_loader == null) return;
        SqlCatalog.Forget(Session); // autocomplete and SmartAssist also see the new names
        _loaded = false;
        Children.Clear();
        Children.Add(Placeholder(Session));
        if (IsExpanded) await EnsureLoadedAsync();
    }

    /// <summary>Shows only the objects (tables, views, procedures, functions) whose name contains the filter.</summary>
    public void ApplyFilter(string filter)
    {
        _filter = filter;
        if (Kind is NodeKind.Table or NodeKind.View or NodeKind.Procedure or NodeKind.Function)
            IsVisible = filter.Length == 0 || Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
        foreach (var child in Children) child.ApplyFilter(filter);
    }

    public static ExplorerNode Info(ServerSession session, string text) => new(NodeKind.Info, text, session);
    private static ExplorerNode Placeholder(ServerSession session) => Info(session, "Loading…");

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
