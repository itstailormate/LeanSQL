using System.Windows.Controls;

namespace LeanSQL.Views.Builder;

/// <summary>The menu entries that run one block alone, for the chips of the strip and the boxes on the canvas.</summary>
internal static class IsolationMenu
{
    /// <param name="whyNot">Gives the reason why the block cannot run alone, or null. The menu asks each time that it opens.</param>
    /// <param name="run">Runs the block. The value is true for a preview.</param>
    public static void AddTo(ContextMenu menu, Func<string?> whyNot, Action<bool> run)
    {
        var all = new MenuItem { Header = "Run in isolation" };
        var preview = new MenuItem { Header = "Preview top 100 in isolation" };
        all.Click += (_, _) => run(false);
        preview.Click += (_, _) => run(true);
        foreach (var item in new[] { all, preview })
        {
            ToolTipService.SetShowOnDisabled(item, true);
            menu.Items.Add(item);
        }
        menu.Opened += (_, _) =>
        {
            var reason = whyNot();
            foreach (var item in new[] { all, preview })
            {
                item.IsEnabled = reason == null;
                item.ToolTip = reason;
            }
        };
    }
}
