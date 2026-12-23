using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace LeanSQL.Views.Editing;

/// <summary>
/// A popup below a text of the editor, with buttons that the mouse must be able to reach. The editor tells that a hover stopped after a
/// movement of only a few pixels. Thus, that event does not close this popup. It stays open while the mouse is on the text or on the popup,
/// and for a short time after that, because the mouse can be on its way between them.
/// </summary>
internal sealed class HoverPopup
{
    private const double Reach = 3; // the mouse is also on the text if it is this near

    private readonly TextView _view;
    private readonly Popup _popup;
    private readonly DispatcherTimer _closing = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private IReadOnlyList<Rect> _text = Array.Empty<Rect>(); // where the text is in the view. It is correct until the view scrolls.

    public HoverPopup(TextView view)
    {
        _view = view;
        _popup = new Popup { PlacementTarget = view, Placement = PlacementMode.Relative, AllowsTransparency = true, StaysOpen = true };
        _closing.Tick += (_, _) => Close();
        view.PreviewMouseHover += (_, e) => e.Handled |= IsMouseOver; // no help for the text that the popup hides
        view.MouseMove += OnMouseMove;
        view.MouseLeave += (_, _) => CloseSoon();
        view.ScrollOffsetChanged += (_, _) => Close();
    }

    public bool IsOpen => _popup.IsOpen;

    public bool IsMouseOver => _popup.Child is { IsMouseOver: true };

    /// <summary>Shows the popup below <paramref name="text"/>, at the horizontal position of the mouse.</summary>
    public void Show(UIElement content, ISegment text, Point mouse)
    {
        Close();
        _text = BackgroundGeometryBuilder.GetRectsForSegment(_view, text).Select(r => Rect.Inflate(r, Reach, 0)).ToList();
        var frame = EditorPopups.Frame(content, new Thickness(12, 9, 12, 10));
        frame.MouseEnter += (_, _) => _closing.Stop();
        frame.MouseLeave += (_, _) => CloseSoon();
        frame.MouseMove += (_, e) => e.Handled = true; // WPF gives the events of a popup also to the view below it
        _popup.Child = frame;
        _popup.HorizontalOffset = mouse.X - 10;
        // No space between the line and the popup. Thus, the mouse goes from one directly to the other.
        _popup.VerticalOffset = _text.Where(r => mouse.Y >= r.Top && mouse.Y <= r.Bottom).Select(r => r.Bottom).DefaultIfEmpty(mouse.Y + 14).First();
        _popup.IsOpen = true;
    }

    public void Close()
    {
        _closing.Stop();
        _popup.IsOpen = false;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var mouse = e.GetPosition(_view);
        if (_text.Any(r => r.Contains(mouse))) _closing.Stop();
        else CloseSoon();
    }

    /// <summary>A timer that runs does not start again. Thus, a mouse that moves in a different place does not keep the popup open.</summary>
    private void CloseSoon()
    {
        if (_popup.IsOpen && !IsMouseOver) _closing.Start();
    }
}
