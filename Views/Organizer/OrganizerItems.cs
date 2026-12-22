using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Media;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Views.Organizer;

/// <summary>A row in the Table Organizer tree: a folder or a table. This is only a model. OrganizerPanel.xaml sets the look.</summary>
public abstract class OrganizerItem : INotifyPropertyChanged
{
    private bool _isVisible = true;

    public bool IsVisible
    {
        get => _isVisible;
        set { if (_isVisible != value) { _isVisible = value; OnChanged(); } }
    }

    private DropZone _dropZone;
    private bool _isPicked;

    /// <summary>The result of a drag over this row: a line above or below it, or (for folders) a highlight for "into".</summary>
    public DropZone DropZone
    {
        get => _dropZone;
        set { if (_dropZone != value) { _dropZone = value; OnChanged(); } }
    }

    /// <summary>Selected with Ctrl+click (tables): the row has a shade, and the right-click menu operates on all selected tables.</summary>
    public bool IsPicked
    {
        get => _isPicked;
        set { if (_isPicked != value) { _isPicked = value; OnChanged(); } }
    }

    /// <summary>Only folders open. A table row ignores this (it is here so that one tree style can bind it).</summary>
    public virtual bool IsExpanded { get => false; set { } }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class FolderItem : OrganizerItem
{
    private readonly ISet<Guid> _expanded;
    private string? _iconColor;

    public FolderItem(OrganizerFolder folder, ThemeKind theme, ISet<Guid> expanded)
    {
        Folder = folder;
        _expanded = expanded;
        RefreshColor(theme);
    }

    public OrganizerFolder Folder { get; }
    public string Name => Folder.Name;
    public ObservableCollection<OrganizerItem> Children { get; } = new();

    /// <summary>The colour of the icon for the current theme ("#RRGGBB"), or null for the normal icon colour.</summary>
    public string? IconColor
    {
        get => _iconColor;
        private set { if (_iconColor != value) { _iconColor = value; OnChanged(); } }
    }

    private bool _openForFilter;

    /// <summary>
    /// Open if the user opened it, or while a filter match is in it. (The app keeps the state by folder ID. Thus, the
    /// tree stays open the same way when the app builds it again after an
    /// edit.) If the user closes it, it closes for the two cases.
    /// </summary>
    public override bool IsExpanded
    {
        get => _openForFilter || _expanded.Contains(Folder.Id);
        set
        {
            if (value == IsExpanded) return;
            if (value) _expanded.Add(Folder.Id);
            else
            {
                _expanded.Remove(Folder.Id);
                _openForFilter = false;
            }
            OnChanged();
        }
    }

    /// <summary>Opens the folder while a filter match is in it. It does not save this as a selection of the user.</summary>
    public void OpenForFilter(bool open)
    {
        var before = IsExpanded;
        _openForFilter = open;
        if (IsExpanded != before) OnChanged(nameof(IsExpanded));
    }

    public void RefreshColor(ThemeKind theme) =>
        IconColor = Folder.Color == null ? null : OrganizerColors.ForTheme(Folder.Color, theme);
}

public sealed class TableItem : OrganizerItem
{
    private ItemState _state = ItemState.Ok;

    public TableItem(TableInFolder inFolder)
    {
        InFolder = inFolder;
        Location = $"{Table.Server} · {Table.Database}";
    }

    /// <summary>The stored table and its folder (for Remove and moves).</summary>
    public TableInFolder InFolder { get; }

    public OrganizerTable Table => InFolder.Table;
    public OrganizerFolder Folder => InFolder.Folder;

    public string Display => Table.Display;
    public string Columns => Table.Columns.Count == 0 ? "" : "· " + string.Join(", ", Table.Columns);
    public string Location { get; }

    public ItemState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            OnChanged();
            OnChanged(nameof(Icon));
            OnChanged(nameof(StateText));
        }
    }

    public string Icon => State == ItemState.NotFound ? "⚠" : "▦";

    public string StateText => State switch
    {
        ItemState.NotFound => "not found",
        ItemState.NotConnected => "not connected",
        _ => ""
    };
}

/// <summary>Builds the tree from the stored folders, and filters it.</summary>
public static class OrganizerItems
{
    public static List<FolderItem> Build(IEnumerable<OrganizerFolder> folders, ThemeKind theme, ISet<Guid> expanded) =>
        folders.Select(f => BuildFolder(f, theme, expanded)).ToList();

    private static FolderItem BuildFolder(OrganizerFolder folder, ThemeKind theme, ISet<Guid> expanded)
    {
        var item = new FolderItem(folder, theme, expanded);
        foreach (var sub in folder.Folders) item.Children.Add(BuildFolder(sub, theme, expanded));
        foreach (var table in folder.Tables) item.Children.Add(new TableItem(new TableInFolder(table, folder)));
        return item;
    }

    /// <summary>Opens or closes the folders and all folders in them ("Expand all" / "Collapse all").</summary>
    public static void SetExpanded(IEnumerable<OrganizerItem> items, bool expanded)
    {
        foreach (var folder in items.OfType<FolderItem>())
        {
            folder.IsExpanded = expanded;
            SetExpanded(folder.Children, expanded);
        }
    }

    /// <summary>
    /// Shows the folders whose name matches (with all items in them), the tables whose "schema.table" matches, and the
    /// folders on the path to each match. An empty filter shows all items. Returns true if an item is visible.
    /// </summary>
    public static bool ApplyFilter(IEnumerable<OrganizerItem> items, string filter)
    {
        var any = false;
        foreach (var item in items) any |= Apply(item, filter.Trim(), parentMatched: false);
        return any;
    }

    private static bool Apply(OrganizerItem item, string filter, bool parentMatched)
    {
        bool Matches(string text) => text.Contains(filter, StringComparison.OrdinalIgnoreCase);
        var show = filter.Length == 0 || parentMatched;

        if (item is FolderItem folder)
        {
            var self = show || Matches(folder.Name);
            var anyChild = false;
            foreach (var child in folder.Children) anyChild |= Apply(child, filter, self);
            folder.IsVisible = self || anyChild;
            folder.OpenForFilter(filter.Length > 0 && anyChild && !self); // the path to a match is open while a filter is on
            return folder.IsVisible;
        }

        item.IsVisible = show || Matches(((TableItem)item).Display);
        return item.IsVisible;
    }
}

/// <summary>
/// "#RRGGBB" → a frozen brush for the folder icon (null → DependencyProperty.UnsetValue, so that the default of a style
/// applies).
/// </summary>
public sealed class HexBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string hex) return System.Windows.DependencyProperty.UnsetValue;
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        catch (FormatException) { return System.Windows.DependencyProperty.UnsetValue; }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
