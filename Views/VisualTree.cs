using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LeanSQL.Views;

/// <summary>Finds items in the WPF visual tree: the tree row below the mouse, a panel in a control, a row to scroll to.</summary>
public static class VisualTree
{
    /// <summary>
    /// The TreeViewItem that contains <paramref name="source"/> (for example, the OriginalSource of an event), if there
    /// is one.
    /// </summary>
    public static TreeViewItem? ContainerAt(object? source)
    {
        var d = source as DependencyObject;
        while (d != null && d is not TreeViewItem)
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as TreeViewItem;
    }

    /// <summary>The nearest parent (or the item itself) that is a <typeparamref name="T"/>.</summary>
    public static T? FindParent<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null && node is not T)
            node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        return node as T;
    }

    /// <summary>The data item of the tree row below <paramref name="source"/>, if it is a <typeparamref name="T"/>.</summary>
    public static T? ItemAt<T>(object? source) where T : class => ContainerAt(source)?.DataContext as T;

    public static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>
    /// The TreeViewItem for the last item of <paramref name="path"/> (each item is a child of the item before it). The method opens
    /// the tree on the way. A virtualizing tree does not create rows below the visible area. Thus, the method scrolls each level into view
    /// (this creates the level) before it looks one level down.
    /// </summary>
    public static TreeViewItem? Realize(ItemsControl tree, IReadOnlyList<object> path)
    {
        ItemsControl parent = tree;
        TreeViewItem? item = null;
        foreach (var node in path)
        {
            parent.ApplyTemplate();
            parent.UpdateLayout();
            item = parent.ItemContainerGenerator.ContainerFromItem(node) as TreeViewItem;
            var index = parent.Items.IndexOf(node);
            if (item == null && index >= 0 && FindChild<VirtualizingStackPanel>(parent) is { } panel)
            {
                panel.BringIndexIntoViewPublic(index);
                parent.UpdateLayout();
                item = parent.ItemContainerGenerator.ContainerFromItem(node) as TreeViewItem;
            }
            if (item == null) return null;
            item.IsExpanded = true;
            parent = item;
        }
        return item;
    }
}
