using System.Text.RegularExpressions;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The page of the user documentation, as the app writes it.</summary>
public class DocumentationTests
{
    private static readonly string Page = Documentation.Page(ThemeKind.Dark);

    [Theory]
    [InlineData(ThemeKind.Dark, "dark")]
    [InlineData(ThemeKind.Light, "light")]
    public void The_page_opens_in_the_theme_of_the_app(ThemeKind theme, string name) =>
        Assert.Contains($"<html lang=\"en\" data-theme=\"{name}\">", Documentation.Page(theme));

    [Fact]
    public void The_page_has_the_version_of_the_app() =>
        Assert.Contains($"<small>{typeof(Documentation).Assembly.GetName().Version!.ToString(3)}</small>", Page);

    [Fact]
    public void Each_link_in_the_page_has_a_target()
    {
        // A page or a section in the HTML, or a page in the list of the script.
        var targets = Regex.Matches(Page, @"\bid=""([\w-]+)""|\['([a-z-]+)','").Select(m => m.Groups[1].Value + m.Groups[2].Value).ToHashSet();
        var links = Regex.Matches(Page, @"href=""#([\w-]+)""").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(links);
        Assert.Empty(links.Where(l => !targets.Contains(l)));
    }

    [Fact]
    public void The_page_needs_no_internet_connection() => Assert.DoesNotMatch(@"(src|href)=""https?:|url\(https?:|@import", Page);
}
