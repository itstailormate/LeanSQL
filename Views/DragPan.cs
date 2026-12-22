using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LeanSQL.Views;

/// <summary>
/// Attached behaviour: drag the content of a ScrollViewer, the same as a map. The middle button
/// (wheel click) moves the content from all positions. The left button moves the content if you push it on the empty content
/// itself (not on a box, line or card on the content). Usage: <c>views:DragPan.Enabled="True"</c>.
/// </summary>
public static class DragPan
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(DragPan), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    /// <summary>The start position of the current pan, and the scroll offsets at that time.</summary>
    private sealed record Pan(MouseButton Button, Point Start, double Horizontal, double Vertical);

    private static readonly DependencyProperty PanProperty = DependencyProperty.RegisterAttached(
        "Pan", typeof(Pan), typeof(DragPan), new PropertyMetadata(null));

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer) return;
        viewer.PreviewMouseDown -= OnDown;
        viewer.PreviewMouseMove -= OnMove;
        viewer.PreviewMouseUp -= OnUp;
        viewer.LostMouseCapture -= OnLostCapture;
        if (!(bool)e.NewValue) return;
        viewer.PreviewMouseDown += OnDown;
        viewer.PreviewMouseMove += OnMove;
        viewer.PreviewMouseUp += OnUp;
        viewer.LostMouseCapture += OnLostCapture;
    }

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        var pans = e.ChangedButton == MouseButton.Middle ||
                   (e.ChangedButton == MouseButton.Left && ReferenceEquals(e.OriginalSource, viewer.Content));
        if (!pans || viewer.GetValue(PanProperty) != null) return;

        viewer.SetValue(PanProperty, new Pan(e.ChangedButton, e.GetPosition(viewer), viewer.HorizontalOffset, viewer.VerticalOffset));
        viewer.CaptureMouse();
        viewer.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private static void OnMove(object sender, MouseEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        if (viewer.GetValue(PanProperty) is not Pan pan) return;
        var moved = e.GetPosition(viewer) - pan.Start;
        viewer.ScrollToHorizontalOffset(pan.Horizontal - moved.X);
        viewer.ScrollToVerticalOffset(pan.Vertical - moved.Y);
        e.Handled = true;
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        if (viewer.GetValue(PanProperty) is not Pan pan || pan.Button != e.ChangedButton) return;
        viewer.ReleaseMouseCapture(); // ends the pan through OnLostCapture
        e.Handled = true;
    }

    private static void OnLostCapture(object sender, MouseEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        viewer.ClearValue(PanProperty);
        viewer.ClearValue(FrameworkElement.CursorProperty);
    }
}
