using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace LeanSQL.Views.Editing;

/// <summary>The shared look of the popups of the editor (autocomplete, parameter hints, hover help).</summary>
public static class EditorPopups
{
    public static Border Frame(UIElement child, Thickness padding)
    {
        var frame = new Border
        {
            Child = child,
            Padding = padding,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 8), // space for the shadow
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 }
        };
        frame.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        frame.SetResourceReference(Border.BorderBrushProperty, "Lean.LineStrongBrush");
        return frame;
    }

    /// <summary>NAME(a, <b>b</b>, c) with the current parameter in bold, then the function description.</summary>
    public static FrameworkElement SignatureView(FunctionInfo function, int current, bool describe)
    {
        var signature = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"), FontSize = 12 };
        signature.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");
        var name = new Run(function.Name);
        name.SetResourceReference(TextElement.ForegroundProperty, "Syntax.Function");
        signature.Inlines.Add(name);
        signature.Inlines.Add(new Run("("));
        var highlighted = function.ParameterAt(current);
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            if (i > 0) signature.Inlines.Add(new Run(", "));
            var parameter = new Run(function.Parameters[i]);
            if (i == highlighted)
            {
                parameter.FontWeight = FontWeights.Bold;
                parameter.SetResourceReference(TextElement.ForegroundProperty, "Lean.AccentBrush");
            }
            signature.Inlines.Add(parameter);
        }
        signature.Inlines.Add(new Run(")"));
        if (!describe) return signature;

        var panel = new StackPanel { MaxWidth = 420 };
        panel.Children.Add(signature);
        var text = new TextBlock { Text = function.Description, Margin = new Thickness(0, 5, 0, 0), FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        panel.Children.Add(text);
        return panel;
    }
}

/// <summary>
/// Function help in an editor. While the caret is in a call, the parameters of the function show above
/// the line, with the current parameter in bold (Esc hides them until the caret goes out of the call). If the mouse is on a
/// function name, the editor shows its syntax and its function.
/// </summary>
public sealed class SignatureHelp
{
    private readonly TextEditor _editor;
    private readonly Popup _hint;
    private readonly ToolTip _hover = new() { Placement = PlacementMode.Mouse };
    private int _dismissedCall = -1; // the "(" of a call whose hint the user closed with Esc

    public static void Attach(TextEditor editor) => _ = new SignatureHelp(editor);

    private SignatureHelp(TextEditor editor)
    {
        _editor = editor;
        var view = editor.TextArea.TextView;
        _hint = new Popup { PlacementTarget = view, Placement = PlacementMode.Relative, AllowsTransparency = true, StaysOpen = true, Focusable = false };
        _hover.SetResourceReference(Control.BackgroundProperty, "Lean.PanelBg");
        _hover.SetResourceReference(Control.BorderBrushProperty, "Lean.LineStrongBrush");

        editor.TextArea.Caret.PositionChanged += (_, _) => Update();
        editor.TextArea.LostKeyboardFocus += (_, _) => _hint.IsOpen = false;
        editor.TextArea.GotKeyboardFocus += (_, _) => Update();
        view.ScrollOffsetChanged += (_, _) => Update();
        editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !_hint.IsOpen) return;
            _dismissedCall = CallAt(_editor.Document, _editor.CaretOffset)?.Open ?? -1;
            _hint.IsOpen = false;
            // not handled: Esc also closes the autocomplete list or the find bar
        };
        view.MouseHover += OnMouseHover;
        view.MouseHoverStopped += (_, _) => _hover.IsOpen = false;
    }

    private void Update()
    {
        var call = _editor.TextArea.IsKeyboardFocusWithin && App.Settings.FunctionHelp ? CallAt(_editor.Document, _editor.CaretOffset) : null;
        if (call is not { } c || FunctionCatalog.Find(c.Name) is not { } function || c.Open == _dismissedCall)
        {
            _hint.IsOpen = false;
            if (call == null) _dismissedCall = -1;
            return;
        }

        var view = _editor.TextArea.TextView;
        view.EnsureVisualLines();
        // Attach to the line of the caret (the call can start on an earlier line). Align it on the left with the name
        // if the name is on that line.
        var caretLine = _editor.Document.GetLineByOffset(_editor.CaretOffset);
        var anchor = c.NameStart >= caretLine.Offset ? c.NameStart : caretLine.Offset;
        var location = new TextViewPosition(_editor.Document.GetLocation(anchor));
        var top = view.GetVisualPosition(location, VisualYPosition.LineTop) - view.ScrollOffset;
        var bottom = view.GetVisualPosition(location, VisualYPosition.LineBottom) - view.ScrollOffset;
        if (bottom.Y < 0 || top.Y > view.ActualHeight)
        {
            _hint.IsOpen = false;
            return;
        }

        // The code sets the position from the measured size of the hint: above the line, or below it if there is no space above.
        // (With Placement = Top, the popup kept the first size while the hint changed. Thus, it moved down over the
        // line that the user typed.)
        var frame = EditorPopups.Frame(EditorPopups.SignatureView(function, c.Argument, describe: false), new Thickness(8, 4, 8, 4));
        frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var shadow = frame.Margin.Bottom;
        var above = top.Y - frame.DesiredSize.Height + shadow - 2;
        _hint.Child = frame;
        _hint.HorizontalOffset = Math.Max(0, top.X - 9);
        _hint.VerticalOffset = above >= 0 ? above : bottom.Y + 2;
        if (!_hint.IsOpen) _hint.IsOpen = true;
        else Reposition(_hint);
    }

    /// <summary>
    /// An open popup moves only when an offset changes. Thus, change one offset a little to make the popup set its
    /// position again.
    /// </summary>
    private static void Reposition(Popup popup)
    {
        var offset = popup.HorizontalOffset;
        popup.HorizontalOffset = offset + 0.01;
        popup.HorizontalOffset = offset;
    }

    private void OnMouseHover(object sender, MouseEventArgs e)
    {
        if (!App.Settings.FunctionHelp) return;
        var view = _editor.TextArea.TextView;
        var position = view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset);
        if (position == null) return;
        var doc = _editor.Document;
        var offset = doc.GetOffset(position.Value.Location);
        var (start, end) = WordAround(doc, offset);
        if (end <= start) return;

        // A "(" follows a function name: LEFT JOIN is not LEFT().
        var next = end;
        while (next < doc.TextLength && char.IsWhiteSpace(doc.GetCharAt(next))) next++;
        if (next >= doc.TextLength || doc.GetCharAt(next) != '(') return;
        if (FunctionCatalog.Find(doc.GetText(start, end - start)) is not { } function) return;

        _hover.Content = EditorPopups.SignatureView(function, current: -1, describe: true);
        _hover.PlacementTarget = view;
        _hover.IsOpen = true;
        e.Handled = true;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static (int Start, int End) WordAround(TextDocument doc, int offset)
    {
        var start = offset;
        while (start > 0 && IsWordChar(doc.GetCharAt(start - 1))) start--;
        var end = offset;
        while (end < doc.TextLength && IsWordChar(doc.GetCharAt(end))) end++;
        return (start, end);
    }

    /// <summary>The call at the caret: the name of the function, its "(" and the argument (0-based) at the caret.</summary>
    public readonly record struct Call(string Name, int NameStart, int Open, int Argument);

    /// <summary>
    /// Reads the text before the caret (a maximum of 4000 characters) and finds the innermost bracket that is still
    /// open. It skips strings, comments and [quoted names]. Returns null if it is not a function call.
    /// </summary>
    public static Call? CallAt(TextDocument doc, int caret) => CallAt(doc.Text, caret);

    public static Call? CallAt(string text, int caret)
    {
        var from = Math.Max(0, caret - 4000);
        var open = new Stack<(int Paren, int Commas)>();
        for (var i = from; i < caret; i++)
        {
            var ch = text[i];
            var next = i + 1 < caret ? text[i + 1] : '\0';
            if (ch == '\'' || ch == '[' || ch == '"')
            {
                var close = ch == '[' ? ']' : ch;
                i++;
                while (i < caret && text[i] != close) i++;
                if (i >= caret) return null; // the caret is in it
            }
            else if (ch == '-' && next == '-')
            {
                while (i < caret && text[i] != '\n') i++;
                if (i >= caret) return null;
            }
            else if (ch == '/' && next == '*')
            {
                var end = text.IndexOf("*/", i + 2, caret - i - 2, StringComparison.Ordinal);
                if (end < 0) return null;
                i = end + 1;
            }
            else if (ch == '(') open.Push((i, 0));
            else if (ch == ')' && open.Count > 0) open.Pop();
            else if (ch == ',' && open.Count > 0)
            {
                var (at, count) = open.Pop();
                open.Push((at, count + 1));
            }
            else if (ch == ';') open.Clear();
        }
        if (open.Count == 0) return null;

        var (paren, commas) = open.Peek();
        var nameEnd = paren;
        while (nameEnd > 0 && char.IsWhiteSpace(text[nameEnd - 1])) nameEnd--;
        var nameStart = nameEnd;
        while (nameStart > 0 && IsWordChar(text[nameStart - 1])) nameStart--;
        if (nameStart == nameEnd) return null;
        return new Call(text[nameStart..nameEnd], nameStart, paren, commas);
    }
}
