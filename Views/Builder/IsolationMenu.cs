using System.Windows.Controls;

namespace LeanSQL.Views.Builder;

/// <summary>The menu entries that run or open one block alone, for the chips of the strip and the boxes on the canvas.</summary>
internal static class IsolationMenu
{
    /// <param name="whyNot">Gives the reason why the block cannot run alone, or null. The menu asks each time that it opens.</param>
    /// <param name="run">Runs the block. The value is true for a preview.</param>
    /// <param name="openAsOwn">Opens a copy of the block in a new tab.</param>
    public static void AddTo(ContextMenu menu, Func<string?> whyNot, Action<bool> run, Action openAsOwn)
    {
        var all = new MenuItem { Header = "Run in isolation" };
        var preview = new MenuItem { Header = "Preview top 100 in isolation" };
        var own = new MenuItem { Header = "Open as its own Visual Query" };
        all.Click += (_, _) => run(false);
        preview.Click += (_, _) => run(true);
        own.Click += (_, _) => openAsOwn();
        var items = new[] { all, preview, own };
        foreach (var item in items)
        {
            ToolTipService.SetShowOnDisabled(item, true);
            menu.Items.Add(item);
        }
        menu.Opened += (_, _) =>
        {
            var reason = whyNot();
            foreach (var item in items)
            {
                item.IsEnabled = reason == null;
                item.ToolTip = reason;
            }
        };
    }
}
