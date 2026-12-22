using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Views.Organizer;

/// <summary>
/// The colour of a folder: ten preset swatches (two rows of five), a hex box with Apply, and Default.
/// Swatches are 24 px circles, with 14 px between them across and 12 px between rows. The selected swatch gets a ring outside it.
/// </summary>
public sealed class ColourPicker : StackPanel
{
    private const double Swatch = 24, Ring = 2, Gap = 2; // the ring is 2 px wide, and 2 px outside the circle
    private const double Across = 14, Down = 12;

    private readonly TextBox _hex;
    private readonly TextBlock _error;

    /// <summary>The user selected a colour: "#RRGGBB", or null for Default.</summary>
    public event EventHandler<string?>? ColorChosen;

    public ColourPicker(string? current, ThemeKind theme)
    {
        Margin = new Thickness(4);
        var grid = new UniformGrid { Columns = 5, Rows = 2, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (dark, _) in OrganizerColors.Presets) grid.Children.Add(SwatchFor(dark, theme, current));
        Children.Add(grid);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        _hex = new TextBox
        {
            Text = current ?? "",
            Width = 90,
            MaxLength = 7,
            FontFamily = (FontFamily)Application.Current.Resources["CodeFont"],
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Any colour as six hex digits, like #1D9E75"
        };
        _hex.TextChanged += (_, _) => _error!.Visibility = Visibility.Collapsed;
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        var placeholder = new TextBlock
        {
            Text = "#RRGGBB",
            FontFamily = _hex.FontFamily,
            Margin = new Thickness(11, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = _hex.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        _hex.TextChanged += (_, _) => placeholder.Visibility = _hex.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var hexBox = new Grid();
        hexBox.Children.Add(_hex);
        hexBox.Children.Add(placeholder);
        row.Children.Add(hexBox);
        row.Children.Add(Button("Apply", Apply));
        row.Children.Add(Button("Default", () => ColorChosen?.Invoke(this, null)));
        Children.Add(row);

        _error = new TextBlock
        {
            Text = "Use six hex digits, like #1D9E75",
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed
        };
        _error.SetResourceReference(TextBlock.ForegroundProperty, "Lean.ErrorBrush");
        Children.Add(_error);
    }

    private FrameworkElement SwatchFor(string dark, ThemeKind theme, string? current)
    {
        var circle = new Ellipse
        {
            Width = Swatch,
            Height = Swatch,
            Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(OrganizerColors.ForTheme(dark, theme))),
            StrokeThickness = 0.5
        };
        circle.SetResourceReference(Shape.StrokeProperty, "Lean.LineStrongBrush");

        var selected = string.Equals(current, dark, StringComparison.OrdinalIgnoreCase);
        var ring = new Border
        {
            Width = Swatch + 2 * (Ring + Gap),
            Height = Swatch + 2 * (Ring + Gap),
            CornerRadius = new CornerRadius((Swatch + 2 * (Ring + Gap)) / 2),
            BorderThickness = new Thickness(selected ? Ring : 0),
            Padding = new Thickness(selected ? Gap : Ring + Gap),
            Background = Brushes.Transparent,
            Child = circle,
            Cursor = Cursors.Hand,
            ToolTip = dark,
            // The wrapper margins change the 32 px rings into 24 px circles with 14 px / 12 px between them.
            Margin = new Thickness((Across - 2 * (Ring + Gap)) / 2, (Down - 2 * (Ring + Gap)) / 2,
                                   (Across - 2 * (Ring + Gap)) / 2, (Down - 2 * (Ring + Gap)) / 2)
        };
        ring.SetResourceReference(Border.BorderBrushProperty, selected ? "Lean.TextBrush" : "Lean.MutedBrush");
        if (!selected)
        {
            // Hover: a quieter ring at the same position as the selected ring.
            ring.MouseEnter += (_, _) => { ring.BorderThickness = new Thickness(Ring); ring.Padding = new Thickness(Gap); };
            ring.MouseLeave += (_, _) => { ring.BorderThickness = new Thickness(0); ring.Padding = new Thickness(Ring + Gap); };
        }
        ring.MouseLeftButtonUp += (_, e) => { e.Handled = true; ColorChosen?.Invoke(this, dark); };
        return ring;
    }

    private void Apply()
    {
        if (OrganizerColors.TryParseHex(_hex.Text, out var hex)) ColorChosen?.Invoke(this, hex);
        else _error.Visibility = Visibility.Visible;
    }

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
        b.Click += (_, _) => click();
        return b;
    }
}
