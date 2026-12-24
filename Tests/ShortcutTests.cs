using System.Windows.Input;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Keyboard shortcuts: the write and read back, and the shortcuts that you cannot assign.</summary>
public class ShortcutTests
{
    [Theory]
    [InlineData("F5")]
    [InlineData("Ctrl+Shift+F")]
    [InlineData("Alt+Pause")]
    [InlineData("Ctrl+Break")]
    [InlineData("Ctrl+/")]
    [InlineData("Ctrl++")]
    [InlineData("Ctrl+1")]
    [InlineData("Ctrl+Space")]
    public void Shortcuts_read_back_as_written(string text) => Assert.Equal(text, Shortcut.Parse(text)?.ToString());

    [Fact]
    public void Reading_is_forgiving_and_rejects_nonsense()
    {
        Assert.Equal(new Shortcut(Key.K, ModifierKeys.Control), Shortcut.Parse(" control+k "));
        Assert.Null(Shortcut.Parse("Ctrl+Banana"));
        Assert.Null(Shortcut.Parse("Hyper+K"));
        Assert.Null(Shortcut.Parse(""));
    }

    [Theory]
    [InlineData("Ctrl+C", false)]
    [InlineData("Ctrl+V", false)]
    [InlineData("Esc", false)]
    [InlineData("K", false)]
    [InlineData("Shift+K", false)]
    [InlineData("Alt+F", false)]
    [InlineData("Ctrl+K", true)]
    [InlineData("F5", true)]
    [InlineData("Shift+F3", true)]
    [InlineData("Ctrl+Shift+C", true)]
    public void Which_shortcuts_can_be_bound(string text, bool allowed) =>
        Assert.Equal(allowed, KeyBindings.WhyNot(Shortcut.Parse(text)!.Value) == null);

    [Fact]
    public void One_block_has_its_own_shortcut_and_execute_keeps_f5()
    {
        Assert.Equal(new[] { "Shift+F5" }, KeyBindings.Info(AppCommand.ExecuteBlock).Defaults.Select(s => s.ToString()));
        Assert.Contains("F5", KeyBindings.Info(AppCommand.Execute).Defaults.Select(s => s.ToString()));
    }

    [Fact]
    public void A_shortcut_of_the_user_is_not_lost_to_a_new_command()
    {
        var map = KeyBindings.Load(new Dictionary<string, List<string>> { ["Beautify"] = new() { "Ctrl+Shift+H" } });
        Assert.Equal(new[] { "Ctrl+Shift+H" }, map[AppCommand.Beautify].Select(s => s.ToString()));
        Assert.Empty(map[AppCommand.History]);
        Assert.Equal(KeyBindings.Info(AppCommand.Execute).Defaults, map[AppCommand.Execute]);
    }

    [Fact]
    public void Built_in_shortcuts_are_all_allowed_and_never_shared()
    {
        var all = KeyBindings.All.SelectMany(c => c.Defaults).ToList();
        Assert.All(all, s => Assert.Null(KeyBindings.WhyNot(s)));
        Assert.Equal(all.Count, all.Distinct().Count());
    }
}
