using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LeanSQL.Views;

/// <summary>
/// Attached behaviour for a calmer mouse wheel: each notch moves a fixed number of pixels and
/// the list glides there instead of jumping. Usage: <c>views:SmoothScroll.Step="40"</c>.
/// Item-based virtualising lists also need <c>VirtualizingPanel.ScrollUnit="Pixel"</c>.
/// </summary>
public static class SmoothScroll
{
    /// <summary>Fraction of the remaining distance covered each frame (higher = snappier).</summary>
    private const double Easing = 0.2;

    public static readonly DependencyProperty StepProperty = DependencyProperty.RegisterAttached(
        "Step", typeof(double), typeof(SmoothScroll), new PropertyMetadata(0.0, OnStepChanged));

    public static double GetStep(DependencyObject d) => (double)d.GetValue(StepProperty);
    public static void SetStep(DependencyObject d, double value) => d.SetValue(StepProperty, value);

    private static readonly ConditionalWeakTable<ScrollViewer, Glide> Glides = new();

    private static void OnStepChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewMouseWheel -= OnWheel;
        if ((double)e.NewValue > 0) element.PreviewMouseWheel += OnWheel;
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var host = (DependencyObject)sender;
        if (NestedListTakesWheel(host, e)) return;
        if (FindScrollViewer(host) is not { } viewer || viewer.ScrollableHeight <= 0) return;

        e.Handled = true;
        Glides.GetValue(viewer, v => new Glide(v)).Add(-e.Delta / 120.0 * GetStep(host));
    }

    /// <summary>
    /// Preview events reach outer elements first, so a smooth-scrolling list nested inside another
    /// (a table box on the builder canvas) would never get the wheel. The outer one steps aside while
    /// the list under the mouse can still move in that direction; at its end the outer one scrolls.
    /// </summary>
    private static bool NestedListTakesWheel(DependencyObject host, MouseWheelEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != host; d = Parent(d))
        {
            if (GetStep(d) <= 0 || FindScrollViewer(d) is not { } inner) continue;
            var canMove = e.Delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight;
            if (canMove) return true;
        }
        return false;
    }

    private static DependencyObject? Parent(DependencyObject d) =>
        d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    /// <summary>Eases one ScrollViewer toward a target offset, one step per rendered frame.</summary>
    private sealed class Glide
    {
        private readonly ScrollViewer _viewer;
        private double _target;
        private double _lastOffset = double.NaN;
        private int _stalledFrames;
        private bool _running;

        public Glide(ScrollViewer viewer) => _viewer = viewer;

        public void Add(double pixels)
        {
            if (!_running) _target = _viewer.VerticalOffset;
            _target = Math.Clamp(_target + pixels, 0, _viewer.ScrollableHeight);
            if (_running) return;
            _running = true;
            CompositionTarget.Rendering += Tick;
        }

        private void Tick(object? sender, EventArgs e)
        {
            var current = _viewer.VerticalOffset;

            // The list can shrink mid-glide (a node collapses), or stop responding; never spin forever.
            _target = Math.Min(_target, _viewer.ScrollableHeight);
            _stalledFrames = Math.Abs(current - _lastOffset) < 0.01 ? _stalledFrames + 1 : 0;
            _lastOffset = current;

            var remaining = _target - current;
            if (Math.Abs(remaining) < 0.5 || _stalledFrames > 5)
            {
                _viewer.ScrollToVerticalOffset(_target);
                Stop();
                return;
            }
            _viewer.ScrollToVerticalOffset(current + remaining * Easing);
        }

        private void Stop()
        {
            CompositionTarget.Rendering -= Tick;
            _running = false;
            _stalledFrames = 0;
            _lastOffset = double.NaN;
        }
    }
}
