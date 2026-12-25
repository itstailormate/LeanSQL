using LeanSQL.Views;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>WPF reads an underscore in the text of a button or a menu item as an access key, and does not show it.</summary>
public class AccessKeysTests
{
    [Theory]
    [InlineData("db_datareader", "db__datareader")]
    [InlineData("_a__b_", "__a____b__")]
    [InlineData("Orders", "Orders")]
    public void An_underscore_of_a_name_shows(string name, string text) => Assert.Equal(text, AccessKeys.Literal(name));
}
