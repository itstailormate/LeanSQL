using System.Windows.Data;
using LeanSQL.Explorer;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The tree shows the default view of the children. A row that the filter hides is not in it, thus WPF does not make it.</summary>
public class ExplorerFilterTests
{
    private readonly ExplorerNode _tables = new(NodeKind.Folder, "Tables", null!, _ => Task.FromResult<IEnumerable<ExplorerNode>>(
        new[] { "dbo.Orders", "dbo.Parcels", "sales.WEB_ORDER" }.Select(name => new ExplorerNode(NodeKind.Table, name, null!)).ToList()));

    private string Shown() => string.Join(", ", CollectionViewSource.GetDefaultView(_tables.Children).Cast<ExplorerNode>().Select(n => n.Name));

    [Fact]
    public async Task The_tree_has_only_the_rows_that_match()
    {
        await _tables.EnsureLoadedAsync();
        _tables.ApplyFilter("order");
        Assert.Equal("dbo.Orders, sales.WEB_ORDER", Shown());
        _tables.ApplyFilter("orders");
        Assert.Equal("dbo.Orders", Shown());
        _tables.ApplyFilter("");
        Assert.Equal("dbo.Orders, dbo.Parcels, sales.WEB_ORDER", Shown());
    }

    [Fact]
    public async Task Tables_that_load_after_the_filter_obey_it()
    {
        _tables.ApplyFilter("parcel");
        await _tables.EnsureLoadedAsync();
        Assert.Equal("dbo.Parcels", Shown());
        Assert.Equal(3, _tables.Children.Count); // the app also finds a hidden table
    }

    [Fact]
    public async Task A_selected_table_that_still_matches_stays_selected()
    {
        await _tables.EnsureLoadedAsync();
        _tables.Children[0].IsSelected = true;
        CollectionViewSource.GetDefaultView(_tables.Children).CollectionChanged += (_, _) => _tables.Children[0].IsSelected = false; // as the tree does
        _tables.ApplyFilter("order");
        Assert.True(_tables.Children[0].IsSelected);
        _tables.ApplyFilter("parcel");
        Assert.False(_tables.Children[0].IsSelected);
    }
}
