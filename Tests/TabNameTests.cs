using LeanSQL.Views;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The name on a query tab, and the file name that comes from it.</summary>
public class TabNameTests
{
    [Fact]
    public void A_given_name_replaces_the_automatic_one()
    {
        var name = new TabName(() => "Query 2");
        Assert.Equal("Query 2", name.Text);
        name.Give("  Late orders ");
        Assert.Equal("Late orders", name.Text);
        Assert.Equal("Late orders", name.Given);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Query 2")]
    public void An_empty_name_brings_the_automatic_one_back(string typed)
    {
        var name = new TabName(() => "Query 2");
        name.Give("Late orders");
        name.Give(typed);
        Assert.Null(name.Given);
        Assert.Equal("Query 2", name.Text);
    }

    /// <summary>If the user only looks at the name and clicks OK, the tab must still follow its file.</summary>
    [Fact]
    public void The_automatic_name_can_change_later()
    {
        var automatic = "Query 2";
        var name = new TabName(() => automatic);
        name.Give("Query 2");
        automatic = "orders.sql";
        Assert.Equal("orders.sql", name.Text);
        name.Give("Late orders");
        name.Forget();
        Assert.Equal("orders.sql", name.Text);
    }

    [Theory]
    [InlineData("Query 2", "Query 2.sql")]
    [InlineData("Orders 2025/12: late?", "Orders 2025_12_ late_.sql")]
    [InlineData("orders.SQL", "orders.SQL")]
    [InlineData("Late orders...", "Late orders.sql")]
    public void The_suggested_file_name_is_valid(string tab, string file) => Assert.Equal(file, SqlFile.NameFor(tab));

    [Fact]
    public void A_recovered_tab_gets_its_number_back_if_it_is_free()
    {
        var numbers = new TabNumbers();
        Assert.Equal(new[] { 1, 2 }, new[] { numbers.Take(), numbers.Take() });
        Assert.Equal(5, numbers.Take(5));
        Assert.Equal(6, numbers.Take(2)); // Query 2 is open
        Assert.Equal(4, numbers.Take(4));
        Assert.Equal(7, numbers.Take());
    }
}
