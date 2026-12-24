using System.Diagnostics;
using System.Windows.Controls;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// The result sets of one run: a tab with a grid for each, before the other tabs of the results panel. Rows come in while the
/// query runs. <see cref="Pump"/> moves them into the grids. A block that runs alone has its own tabs after those of the full query.
/// </summary>
public sealed class ResultGridTabs
{
    private readonly TabControl _tabs;
    private readonly List<(ResultSet Rs, TabItem Tab, ResultGrid Grid)> _items = new();

    private readonly ResultGridTabs? _after;

    /// <param name="after">The tabs that come before these tabs. Null: these tabs are the first.</param>
    public ResultGridTabs(TabControl tabs, ResultGridTabs? after = null)
    {
        _tabs = tabs;
        _after = after;
    }

    /// <summary>The text of the tabs before the number of rows, for example "CTE src". If this is null, it is "Results 1".</summary>
    public string? Label { get; set; }

    public bool IsEmpty => _items.Count == 0;

    /// <summary>All rows received until now, also those that are not in memory.</summary>
    public long RowCount => _items.Sum(i => i.Rs.TotalRows);

    /// <summary>The grid on the screen, or the first grid if a different tab shows. Null if there are no grids.</summary>
    public ResultGrid? Current =>
        (_tabs.SelectedItem as TabItem)?.Content as ResultGrid ?? (IsEmpty ? null : _items[0].Grid);

    /// <summary>Gives a result set a tab, before its rows come. The first tab opens.</summary>
    public ResultGrid Add(ResultSet rs)
    {
        var grid = new ResultGrid(rs);
        var tab = new TabItem { Content = grid };
        SetHeader(tab, Header(rs, _items.Count + 1));
        _tabs.Items.Insert((_after?._items.Count ?? 0) + _items.Count, tab);
        _items.Add((rs, tab, grid));
        if (_items.Count == 1) _tabs.SelectedItem = tab;
        return grid;
    }

    /// <summary>Moves received rows into the grids, in chunks, until the time budget is used.</summary>
    public void Pump(TimeSpan budget)
    {
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < _items.Count; i++)
        {
            var (rs, tab, grid) = _items[i];
            var moved = 0;
            int chunk;
            while (clock.Elapsed < budget && (chunk = rs.Publish(1_000)) > 0) moved += chunk;
            if (moved > 0) grid.RowsAdded();
            SetHeader(tab, Header(rs, i + 1));
        }
    }

    /// <summary>The run ended: moves the rows that still wait, and looks for JSON columns in results that are shorter than the sample.</summary>
    public void Complete()
    {
        Pump(TimeSpan.MaxValue);
        foreach (var (_, _, grid) in _items) grid.DetectJsonColumns();
    }

    /// <summary>Removes the tabs and releases their data (also the temp files).</summary>
    public void Clear()
    {
        foreach (var (rs, tab, _) in _items)
        {
            rs.Dispose();
            _tabs.Items.Remove(tab);
        }
        _items.Clear();
    }

    /// <summary>True if <paramref name="grid"/> is in one of these tabs.</summary>
    public bool Contains(ResultGrid? grid) => grid != null && _items.Any(i => i.Grid == grid);

    private string Header(ResultSet rs, int number)
    {
        var name = Label ?? $"Results {number}";
        return !rs.IsComplete ? $"{name} ({rs.TotalRows:N0}…)"
            : rs.Partial ? $"{name} ({rs.TotalRows:N0}, incomplete)"
            : rs.Truncated ? $"{name} ({rs.KeptRows:N0} of {rs.TotalRows:N0})"
            : $"{name} ({rs.TotalRows:N0})";
    }

    /// <summary>
    /// Sets the text only if it changed, to prevent an unnecessary layout of the tab. A label goes into a TextBlock, because a
    /// plain header does not show the underscore of a name.
    /// </summary>
    private void SetHeader(TabItem tab, string text)
    {
        if (Label == null)
        {
            if (!Equals(tab.Header, text)) tab.Header = text;
        }
        else if (tab.Header is not TextBlock shown) tab.Header = new TextBlock { Text = text };
        else if (shown.Text != text) shown.Text = text;
    }
}
