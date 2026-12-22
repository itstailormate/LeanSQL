using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// A frame around an Execute button that shows the run. A dashed yellow line moves while the query runs
/// (also before rows come). Then the line is solid green (or red after errors) for some seconds.
/// The frame wraps the button in the layout and draws itself. Thus, it shows at all positions of the button.
/// (An adorner can be clipped or removed when the user changes to a different tab and back.)
/// </summary>
public sealed class RunFrame : Border
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(RunState), typeof(RunFrame),
        new FrameworkPropertyMetadata(RunState.Idle, FrameworkPropertyMetadataOptions.AffectsRender, OnStateChanged));

    private readonly DispatcherTimer _march = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private double _offset;

    public RunFrame()
    {
        Padding = new Thickness(3);
        SnapsToDevicePixels = true;
        _march.Tick += (_, _) =>
        {
            _offset -= 0.5;
            InvalidateVisual();
        };
        Unloaded += (_, _) => _march.Stop();
        Loaded += (_, _) => { if (State == RunState.Running) _march.Start(); };
    }

    public RunState State
    {
        get => (RunState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var frame = (RunFrame)d;
        if ((RunState)e.NewValue == RunState.Running) frame._march.Start();
        else frame._march.Stop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (State == RunState.Idle) return;
        var key = State switch
        {
            RunState.Running => "Lean.BusyBrush",
            RunState.Failed => "Lean.ErrorBrush",
            _ => "Lean.GoodBrush"
        };
        var pen = new Pen(Theme.Brush(key), 1.6);
        if (State == RunState.Running) pen.DashStyle = new DashStyle(new[] { 3.0, 2.0 }, _offset);
        dc.DrawRoundedRectangle(null, pen, new Rect(0.8, 0.8, Math.Max(0, ActualWidth - 1.6), Math.Max(0, ActualHeight - 1.6)), 7, 7);
    }
}
