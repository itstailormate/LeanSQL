using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LeanSQL.Services;

namespace LeanSQL.Views.Analysis;

/// <summary>
/// Small parts that the views of the database analysis window share: themed text, buttons, clickable rows, numbers.
/// </summary>
internal static class AnalysisUi
{
    public static TextBlock Text(string text, string brush = "Lean.TextBrush", double size = 13, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static TextBlock Heading(string text) => Text(text, "Lean.SubtleTextBrush", 12, FontWeights.Medium);

    /// <summary>Muted explanatory text that wraps.</summary>
    public static TextBlock Note(string text)
    {
        var t = Text(text, "Lean.MutedBrush", 12);
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    /// <summary>A label on the left (shortened if it is long) and a value on the right.</summary>
    public static DockPanel Pair(string label, string value, string valueBrush = "Lean.SubtleTextBrush")
    {
        var dock = new DockPanel();
        var v = Text(value, valueBrush, 12);
        v.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(v, Dock.Right);
        dock.Children.Add(v);
        var l = Text(label, size: 12);
        l.TextTrimming = TextTrimming.CharacterEllipsis;
        dock.Children.Add(l);
        return dock;
    }

    public static Button SmallButton(string text, Action click, string? tip = null)
    {
        var button = new Button { Content = AccessKeys.Literal(text), Margin = new Thickness(6, 0, 0, 0), ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
        button.SetResourceReference(FrameworkElement.StyleProperty, "SmallButton");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A row that shows a highlight when the mouse is on it, and runs <paramref name="click"/> when the user clicks it.</summary>
    public static Border ClickRow(UIElement content, Action click, string? tip = null)
    {
        var row = new Border { Child = content, Padding = new Thickness(6, 3, 6, 3), Cursor = Cursors.Hand, ToolTip = tip, Background = Brushes.Transparent, CornerRadius = new CornerRadius(4) };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Lean.LineBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, e) => { click(); e.Handled = true; };
        return row;
    }

    /// <summary>A panel with a heading, the same as the sections of the Overview.</summary>
    public static Border Section(string heading, UIElement body, out TextBlock headingText)
    {
        headingText = Heading(heading);
        headingText.Margin = new Thickness(0, 0, 0, 6);
        var dock = new DockPanel();
        DockPanel.SetDock(headingText, Dock.Top);
        dock.Children.Add(headingText);
        dock.Children.Add(body);
        var border = new Border { Child = dock, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(4), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        border.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        border.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");
        return border;
    }

    public static Border Section(string heading, UIElement body) => Section(heading, body, out _);

    public static string Count(long n) => n.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>KB, MB, GB or TB with one decimal (KB without a decimal).</summary>
    public static string Size(long kb)
    {
        if (kb < 1024) return $"{Count(kb)} KB";
        double v = kb / 1024.0;
        foreach (var unit in new[] { "MB", "GB", "TB" })
        {
            if (v < 1024 || unit == "TB") return v.ToString("N1", CultureInfo.CurrentCulture) + " " + unit;
            v /= 1024;
        }
        return "";
    }
}

/// <summary>The functions that the window needs from each of its two tab views.</summary>
internal interface IAnalysisView
{
    /// <summary>
    /// The picture (after Leave out) changed. Build the view again, and keep the selection and modes if they still
    /// exist.
    /// </summary>
    void ShowPicture();

    /// <summary>The filter box of the window changed.</summary>
    void ApplyFilter(string text);

    /// <summary>The selections of the Export ▾ menu for this tab.</summary>
    IReadOnlyList<(string Label, Action Run)> ExportChoices { get; }
}

/// <summary>
/// A segmented choice (the Segment style of the app in a ToolGroup border). <paramref name="changed"/> runs only on clicks.
/// <see cref="Select"/> sets the choice from code and does not call it. Thus, callers do not need "set from code" flags.
/// </summary>
internal sealed class SegmentGroup : Border
{
    private readonly RadioButton[] _buttons;
    private bool _quiet;

    public SegmentGroup(IReadOnlyList<string> labels, int selected, Action<int> changed)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var group = Guid.NewGuid().ToString("N");
        _buttons = new RadioButton[labels.Count];
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var rb = new RadioButton { Content = labels[i], GroupName = group, IsChecked = i == selected };
            rb.SetResourceReference(StyleProperty, "Segment");
            rb.Checked += (_, _) => { if (!_quiet) changed(index); };
            _buttons[i] = rb;
            panel.Children.Add(rb);
        }
        Child = panel;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(0, 0, 10, 0);
        SetResourceReference(StyleProperty, "ToolGroup");
    }

    public void Select(int index)
    {
        _quiet = true;
        try { _buttons[index].IsChecked = true; }
        finally { _quiet = false; }
    }
}
