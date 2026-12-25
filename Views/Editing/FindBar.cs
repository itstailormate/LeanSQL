using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

using LeanSQL.Services;

namespace LeanSQL.Views.Editing;

/// <summary>
/// Ctrl+F find and Ctrl+H replace for a SQL editor: a small bar in the top-right corner of the editor.
/// Each match has an orange highlight. The current match has a stronger highlight. Enter / ↓ / F3 go to the next match.
/// Shift+Enter / ↑ / Shift+F3 go to the previous match. Esc closes the bar. If replace is open, the search box
/// shows "To replace", and a "Replace with" box, Replace and Replace all show. If more than one line is selected when the bar
/// opens, it searches only in the selection, until it closes.
/// </summary>
public sealed class FindBar : Adorner
{
    private static readonly ConditionalWeakTable<TextEditor, FindBar> Bars = new();

    private static readonly Brush MatchFill = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xA5, 0x00)));
    private static readonly Brush CurrentFill = Frozen(new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0x8C, 0x00)));
    private static readonly Pen MatchPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xA5, 0x00)), 1));

    private readonly TextEditor _editor;
    private readonly Border _panel;
    private readonly TextBox _find = new() { Width = 220, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _replace = new() { Width = 220, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _findLabel = MakeLabel("Find");
    private readonly TextBlock _count = MakeLabel("");
    private readonly ToggleButton _matchCase = new() { Content = "Aa", ToolTip = "Match case", MinWidth = 0, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(4, 0, 0, 0) };
    private readonly ToggleButton _replaceToggle = new() { Content = "⇄", ToolTip = KeyBindings.Tip("Replace", AppCommand.Replace), MinWidth = 0, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 6, 0) };
    private readonly FrameworkElement _replaceRow;
    private readonly Renderer _renderer = new();
    private bool _open;
    private (TextAnchor Start, TextAnchor End)? _range; // the selection to search in. Null: the full script

    private FindBar(TextEditor editor) : base(editor.TextArea)
    {
        _editor = editor;

        var findRow = Row(_replaceToggle, _findLabel, _find, _matchCase, _count,
            MakeButton("↑", WithKeys("Previous match", "Shift+Enter", AppCommand.FindPrevious), () => Move(-1)),
            MakeButton("↓", WithKeys("Next match", "Enter", AppCommand.FindNext), () => Move(+1)),
            MakeButton("✕", "Close (Esc)", Close));
        _replaceRow = Row(Spacer(), MakeLabel("Replace with"), _replace,
            MakeButton("Replace", "Replace this match and go to the next", ReplaceOne),
            MakeButton("Replace all", "Replace every match", ReplaceAll));
        _replaceRow.Margin = new Thickness(0, 6, 0, 0);

        var stack = new StackPanel();
        stack.Children.Add(findRow);
        stack.Children.Add(_replaceRow);
        _panel = new Border
        {
            Child = stack,
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 6, 22, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.3 }
        };
        _panel.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        _panel.SetResourceReference(Border.BorderBrushProperty, "Lean.LineStrongBrush");
        AddVisualChild(_panel);

        _find.TextChanged += (_, _) => Search(keepPosition: true);
        _matchCase.Click += (_, _) => Search(keepPosition: true);
        _replaceToggle.Click += (_, _) => ShowReplace(_replaceToggle.IsChecked == true);
        _find.PreviewKeyDown += BarKeyDown;
        _replace.PreviewKeyDown += BarKeyDown;
        _panel.KeyDown += (_, e) => // after a click, a button of the bar has the focus
        {
            if (e.Key != Key.Escape) return;
            Close();
            e.Handled = true;
        };
        editor.Document.TextChanged += (_, _) => { if (_open) Search(keepPosition: true); };
        editor.TextArea.TextView.BackgroundRenderers.Add(_renderer);
    }

    /// <summary>The Find / Replace / Find next / Find previous shortcuts in the editor (you can change them in Settings).</summary>
    public static void Attach(TextEditor editor)
    {
        editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (KeyBindings.Matches(AppCommand.Find, e)) Open(editor, replace: false);
            else if (KeyBindings.Matches(AppCommand.Replace, e) && !editor.IsReadOnly) Open(editor, replace: true);
            else if (KeyBindings.Matches(AppCommand.FindNext, e) && Bars.TryGetValue(editor, out var next) && next._open) next.Move(+1);
            else if (KeyBindings.Matches(AppCommand.FindPrevious, e) && Bars.TryGetValue(editor, out var previous) && previous._open) previous.Move(-1);
            else if (e.Key == Key.Escape && Bars.TryGetValue(editor, out var open) && open._open) open.Close();
            else return;
            e.Handled = true;
        };
    }

    /// <summary>Opens the bar, with the selected text (one line of it) as the search text.</summary>
    public static void Open(TextEditor editor, bool replace)
    {
        if (AdornerLayer.GetAdornerLayer(editor.TextArea) is not { } layer) return;
        var bar = Bars.GetValue(editor, e => new FindBar(e));
        if (!bar._open)
        {
            layer.Add(bar);
            bar._open = true;
        }
        // This never clears the range: "Find next" selects its match, and the limit must stay after that. Only Close clears it.
        if (editor.SelectedText.Contains('\n')) bar._range = RangeOf(editor);
        else if (editor.SelectionLength > 0) bar._find.Text = editor.SelectedText;
        bar.ShowReplace(replace && !editor.IsReadOnly);
        bar._replaceToggle.Visibility = editor.IsReadOnly ? Visibility.Collapsed : Visibility.Visible;
        bar.Search(keepPosition: true);
        bar._find.Focus();
        bar._find.SelectAll();
    }

    /// <summary>The selection. It moves and grows with the text, and it stays valid if its text is replaced.</summary>
    private static (TextAnchor Start, TextAnchor End) RangeOf(TextEditor editor)
    {
        TextAnchor At(int offset, AnchorMovementType movement)
        {
            var anchor = editor.Document.CreateAnchor(offset);
            anchor.MovementType = movement;
            anchor.SurviveDeletion = true;
            return anchor;
        }
        return (At(editor.SelectionStart, AnchorMovementType.BeforeInsertion),
            At(editor.SelectionStart + editor.SelectionLength, AnchorMovementType.AfterInsertion));
    }

    private void Close()
    {
        if (!_open) return;
        _open = false;
        _range = null;
        AdornerLayer.GetAdornerLayer(_editor.TextArea)?.Remove(this);
        _renderer.Matches.Clear();
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        _editor.TextArea.Focus();
    }

    /// <summary>"Next match (Enter, F3)": the key of the bar, then the shortcuts of the command.</summary>
    private static string WithKeys(string text, string ownKey, AppCommand command) =>
        $"{text} ({string.Join(", ", KeyBindings.For(command).Select(k => k.ToString()).Prepend(ownKey))})";

    private void ShowReplace(bool show)
    {
        _replaceToggle.IsChecked = show;
        _replaceRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _findLabel.Text = show ? "To replace" : "Find";
    }

    private void BarKeyDown(object sender, KeyEventArgs e)
    {
        var shift = Keyboard.Modifiers == ModifierKeys.Shift;
        if (e.Key == Key.Enter && sender == _replace) ReplaceOne();
        else if (e.Key == Key.Enter) Move(shift ? -1 : +1);
        else if (KeyBindings.Matches(AppCommand.FindNext, e)) Move(+1);
        else if (KeyBindings.Matches(AppCommand.FindPrevious, e)) Move(-1);
        else if (KeyBindings.Matches(AppCommand.Replace, e) && !_editor.IsReadOnly) ShowReplace(true);
        else if (e.Key == Key.Escape) Close();
        else return;
        e.Handled = true;
    }

    // ───────────────────────────── searching ─────────────────────────────

    private void Search(bool keepPosition)
    {
        var term = _find.Text;
        var matches = _renderer.Matches;
        matches.Clear();
        if (_range is { } range && range.Start.Offset >= range.End.Offset) _range = null; // its text is deleted
        var text = _editor.Document.Text;
        var found = TextSearch.Find(text, term, _matchCase.IsChecked == true, _range?.Start.Offset ?? 0, _range?.End.Offset ?? text.Length);
        matches.AddRange(found.Select(at => new TextSegment { StartOffset = at, Length = term.Length }));

        // Stay on the match at the caret (or move to the first match after the caret).
        var caret = keepPosition ? _editor.SelectionStart : _editor.CaretOffset;
        _renderer.Current = matches.Count == 0 ? -1 : Math.Max(0, matches.FindIndex(m => m.StartOffset >= caret));
        ShowCurrent(select: false);
    }

    private void Move(int by)
    {
        var count = _renderer.Matches.Count;
        if (count == 0) return;
        _renderer.Current = ((_renderer.Current + by) % count + count) % count;
        ShowCurrent(select: true);
    }

    private void ShowCurrent(bool select)
    {
        var matches = _renderer.Matches;
        var count = matches.Count == 0 ? "No results" : $"{_renderer.Current + 1} of {matches.Count}";
        _count.Text = _find.Text.Length == 0 ? "" : _range == null ? count : count + " in the selection";
        _count.SetResourceReference(TextBlock.ForegroundProperty, matches.Count == 0 && _find.Text.Length > 0 ? "Lean.ErrorBrush" : "Lean.SubtleTextBrush");
        if (_renderer.Current >= 0)
        {
            var match = matches[_renderer.Current];
            if (select) _editor.Select(match.StartOffset, match.Length);
            var location = _editor.Document.GetLocation(match.StartOffset);
            _editor.ScrollTo(location.Line, location.Column);
        }
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    private void ReplaceOne()
    {
        if (_editor.IsReadOnly || _renderer.Current < 0) return;
        var match = _renderer.Matches[_renderer.Current];
        _editor.Document.Replace(match.StartOffset, match.Length, _replace.Text);
        _editor.CaretOffset = match.StartOffset + _replace.Text.Length; // Search (on TextChanged) selects the next match from this position
        Search(keepPosition: false);
        ShowCurrent(select: true);
    }

    private void ReplaceAll()
    {
        if (_editor.IsReadOnly || _renderer.Matches.Count == 0) return;
        var doc = _editor.Document;
        var matches = _renderer.Matches.ToList();
        doc.BeginUpdate(); // one undo step
        try
        {
            for (var i = matches.Count - 1; i >= 0; i--) doc.Replace(matches[i].StartOffset, matches[i].Length, _replace.Text);
        }
        finally
        {
            doc.EndUpdate();
        }
        _count.Text = $"Replaced {matches.Count}";
    }

    // ───────────────────────────── layout ─────────────────────────────

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _panel;

    protected override Size MeasureOverride(Size constraint)
    {
        _panel.Measure(constraint);
        return constraint;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = _panel.DesiredSize;
        _panel.Arrange(new Rect(Math.Max(0, finalSize.Width - size.Width), 0, size.Width, size.Height));
        return finalSize;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children)
        {
            if (child is FrameworkElement { } element && element.Margin == default && child is not TextBox)
                element.Margin = new Thickness(4, 0, 0, 0);
            row.Children.Add(child);
        }
        return row;
    }

    private static TextBlock MakeLabel(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 11.5, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Lean.SubtleTextBrush");
        return label;
    }

    /// <summary>Keeps the replace row aligned below the search box.</summary>
    private static FrameworkElement Spacer() =>
        new Border { Width = 30, Margin = new Thickness(0, 0, 6, 0) };

    private static Button MakeButton(string text, string tip, Action click)
    {
        var button = new Button { Content = text, ToolTip = tip, MinWidth = 0, Padding = new Thickness(8, 1, 8, 1), FontSize = 12 };
        button.Click += (_, _) => click();
        return button;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    /// <summary>Draws the matches behind the text in orange. The current match is stronger.</summary>
    private sealed class Renderer : IBackgroundRenderer
    {
        public List<TextSegment> Matches { get; } = new();
        public int Current { get; set; } = -1;

        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (Matches.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0) return;
            var first = textView.VisualLines[0].FirstDocumentLine.Offset;
            var last = textView.VisualLines[^1].LastDocumentLine.EndOffset;
            for (var i = 0; i < Matches.Count; i++)
            {
                var match = Matches[i];
                if (match.EndOffset < first || match.StartOffset > last) continue;
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, match))
                    drawingContext.DrawRectangle(i == Current ? CurrentFill : MatchFill, MatchPen, rect);
            }
        }
    }
}
