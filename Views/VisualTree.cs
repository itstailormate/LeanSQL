using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LeanSQL.Views;

/// <summary>Finding things in WPF's visual tree: the tree row under the mouse, a panel inside a control, a row to scroll to.</summary>
public static class VisualTree
{
    /// <summary>The TreeViewItem that contains <paramref name="source"/> (e.g. an event's OriginalSource), if any.</summary>
    public static TreeViewItem? ContainerAt(object? source)
    {
        var d = source as DependencyObject;
        while (d != null && d is not TreeViewItem)
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as TreeViewItem;
    }

    /// <summary>The data item of the tree row under <paramref name="source"/>, when it's a <typeparamref name="T"/>.</summary>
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
    /// The TreeViewItem for the last item of <paramref name="path"/> (each item a child of the one before), opening
    /// the way. A virtualising tree hasn't created rows below the visible area, so each level is scrolled into view
    /// (which creates it) before looking one level down.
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
