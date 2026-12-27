using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The user documentation, as the app writes it.</summary>
public class DocumentationTests
{
    private static readonly string Html = Documentation.Html(ThemeKind.Dark);

    private static List<string> All(string text, string pattern) => Regex.Matches(text, pattern).Select(m => m.Groups[1].Value).ToList();

    [Theory]
    [InlineData(ThemeKind.Dark, "dark")]
    [InlineData(ThemeKind.Light, "light")]
    public void It_opens_in_the_theme_of_the_app(ThemeKind theme, string name) =>
        Assert.Contains($"<html lang=\"en\" data-theme=\"{name}\">", Documentation.Html(theme));

    /// <summary>A theme that the browser keeps would replace the theme of the app each time the user opens the documentation.</summary>
    [Fact]
    public void The_browser_does_not_keep_a_theme() => Assert.DoesNotContain("localStorage", Html);

    [Fact]
    public void It_has_the_version_of_the_app() =>
        Assert.Contains($"<small>{typeof(Documentation).Assembly.GetName().Version!.ToString(3)}</small>", Html);

    [Fact]
    public void The_README_has_the_version_of_the_app()
    {
        var version = typeof(Documentation).Assembly.GetName().Version!.ToString(3);
        Assert.Contains($"Current version: **{version}**", File.ReadAllText(Path.Combine(Repository(), "README.md")));
    }

    internal static string Repository([CallerFilePath] string test = "") => Path.GetDirectoryName(Path.GetDirectoryName(test))!;

    [Fact]
    public void The_contents_list_has_each_page_one_time()
    {
        var list = Regex.Match(Html, @"const pages=\[.*?\];", RegexOptions.Singleline).Value;
        var pages = All(Html, @"<article id=""([\w-]+)""");
        Assert.NotEmpty(pages);
        Assert.Equal(pages.Order(), All(list, @"\['([a-z-]+)','").Order());
    }

    [Fact]
    public void Each_link_has_one_target()
    {
        var targets = All(Html, @"\sid=""([\w-]+)""");
        Assert.Equal(targets.Distinct().Count(), targets.Count);
        Assert.Empty(All(Html, @"href=""#([\w-]+)""").Except(targets));
    }

    /// <summary>The history window opens the documentation at this section.</summary>
    [Fact]
    public void It_can_open_at_a_section()
    {
        Assert.Contains("data-theme=\"dark\" data-start=\"history-passwords\">", Documentation.Html(ThemeKind.Dark, "history-passwords"));
        Assert.Contains("id=\"history-passwords\"", Html);
    }

    /// <summary>A link that the user can click may go to the internet. All other items must be in the file.</summary>
    [Fact]
    public void It_needs_no_internet_connection() => Assert.DoesNotMatch(@"src=""https?:|<link\b|url\(https?:|@import", Html);

    /// <summary>The page of the shortcuts lists the built-in shortcuts of all commands.</summary>
    [Fact]
    public void It_lists_each_built_in_shortcut()
    {
        var page = Regex.Match(Html, @"<article id=""shortcuts"".*?</article>", RegexOptions.Singleline).Value.Replace("<kbd>", "").Replace("</kbd>", "");
        Assert.All(KeyBindings.All.SelectMany(c => c.Defaults), s => Assert.Matches($@"(<td>|or ){Regex.Escape(s.ToString())}(</td>| or)", page));
    }
}
