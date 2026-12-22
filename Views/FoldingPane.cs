using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace LeanSQL.Views;

/// <summary>
/// A pane below an editor or canvas (the SQL of Visual Query, the results area of the two tabs). It folds to its
/// heading bar. If you drag its top edge, the pane changes its size, and the row above gives or gets the space. You can
/// also hide the full pane (the Visual Query results, until the first run).
/// </summary>
public sealed class FoldingPane
{
    private const double MinBody = 60;     // the minimum size of an open pane
    private const double MinCanvas = 120;  // the minimum size that the row above always keeps

    private readonly RowDefinition _row;
    private readonly RowDefinition _canvasRow;
    private readonly FrameworkElement _pane;
    private readonly UIElement _body;
    private readonly FrameworkElement _chevron;
    private readonly Thumb _grip;
    private double _height;
    private bool _shown = true;

    public FoldingPane(RowDefinition row, RowDefinition canvasRow, FrameworkElement pane, UIElement body,
        FrameworkElement chevron, Thumb grip, double height)
    {
        _row = row;
        _canvasRow = canvasRow;
        _pane = pane;
        _body = body;
        _chevron = chevron;
        _grip = grip;
        _height = height;
        grip.DragDelta += (_, e) =>
        {
            if (IsFolded || !_shown) return;
            var most = _row.ActualHeight + Math.Max(0, _canvasRow.ActualHeight - MinCanvas);
            _height = Math.Clamp(_row.ActualHeight - e.VerticalChange, MinBody, most);
            _row.Height = new GridLength(_height);
        };
        Apply();
    }

    public bool IsFolded { get; private set; }

    public bool IsShown => _shown;

    public void Toggle() => SetFolded(!IsFolded);

    public void SetFolded(bool folded)
    {
        IsFolded = folded;
        Apply();
    }

    /// <summary>Shows or hides the full pane (with the heading).</summary>
    public void SetShown(bool shown)
    {
        _shown = shown;
        Apply();
    }

    private void Apply()
    {
        _pane.Visibility = _shown ? Visibility.Visible : Visibility.Collapsed;
        _body.Visibility = IsFolded ? Visibility.Collapsed : Visibility.Visible;
        _row.Height = !_shown ? new GridLength(0) : IsFolded ? GridLength.Auto : new GridLength(_height);
        _grip.IsEnabled = _shown && !IsFolded;
        _grip.Cursor = _grip.IsEnabled ? System.Windows.Input.Cursors.SizeNS : null;
        _chevron.RenderTransform = new RotateTransform(IsFolded ? -90 : 0);
    }
}
