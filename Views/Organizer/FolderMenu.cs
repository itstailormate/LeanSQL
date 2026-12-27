using System.Windows;
using System.Windows.Controls;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Views.Organizer;

/// <summary>Menus and prompts about organizer folders. The Servers view and the organizer share them.</summary>
public static class FolderMenu
{
    /// <summary>
    /// A submenu that shows all folders by their path ("Shop › Billing"). If <paramref name="newFolder"/> is given, it adds
    /// "New folder…" at the end (it creates the folder, or returns null if the user cancels).
    /// </summary>
    public static MenuItem Build(string header, IEnumerable<OrganizerFolder> folders, Action<OrganizerFolder> onPick,
        Func<OrganizerFolder?>? newFolder = null)
    {
        var menu = new MenuItem { Header = header };
        foreach (var (folder, path) in OrganizerRules.FolderPaths(folders))
        {
            // A TextBlock header. Thus, an underscore in a folder name is not an access key.
            var item = new MenuItem { Header = new TextBlock { Text = path } };
            item.Click += (_, _) => onPick(folder);
            menu.Items.Add(item);
        }
        if (newFolder == null) return menu;

        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var create = new MenuItem { Header = "New folder…" };
        create.Click += (_, _) => { if (newFolder() is { } folder) onPick(folder); };
        menu.Items.Add(create);
        return menu;
    }

    /// <summary>Asks for a folder name. Returns null if the user cancels or types no name.</summary>
    public static string? AskName(Window? owner, string heading = "New folder", string message = "Name for the folder:", string initial = "New folder")
    {
        var name = ThemedDialog.AskText(owner, heading, message, initial)?.Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }
}
