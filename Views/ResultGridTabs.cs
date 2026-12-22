using System.Diagnostics;
using System.Windows.Controls;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// The result sets of one run: a tab with a grid for each, before the other tabs of the results panel. Rows come in while the
/// query runs. <see cref="Pump"/> moves them into the grids.
/// </summary>
public sealed class ResultGridTabs
{
    private readonly TabControl _tabs;
    private readonly List<(ResultSet Rs, TabItem Tab, ResultGrid Grid)> _items = new();

    public ResultGridTabs(TabControl tabs) => _tabs = tabs;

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
        var tab = new TabItem { Content = grid, Header = Header(rs, _items.Count + 1) };
        _tabs.Items.Insert(_items.Count, tab);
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
            var header = Header(rs, i + 1);
            if (!Equals(tab.Header, header)) tab.Header = header; // only if the text changed, to prevent an unnecessary layout of the tab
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

    private static string Header(ResultSet rs, int number) =>
        !rs.IsComplete ? $"Results {number} ({rs.TotalRows:N0}…)"
        : rs.Truncated ? $"Results {number} ({rs.KeptRows:N0} of {rs.TotalRows:N0})"
        : $"Results {number} ({rs.TotalRows:N0})";
}
