using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LeanSQL.Views.Editing;

namespace LeanSQL.Views.Analysis;

/// <summary>
/// Selects the centre table of the schema map from typed text. It is a themed text box (the same as the filter box)
/// that shows the current table, and a
/// popup list in the autocomplete style with the tables whose name contains the typed text (<see cref="Matches"/>).
/// Up / Down move the selection. Enter or a click selects a table. Esc, or a move out of the box, puts the current table back. The clear
/// (×) button of the box empties it for a new search.
/// <see cref="Show"/> sets the visible table and does not raise <see cref="Picked"/>.
/// </summary>
internal sealed class TablePicker : Grid
{
    public sealed record Choice(int Id, string Name);

    private const int MaxShown = 200;

    private readonly TextBox _box = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hint = AnalysisUi.Text("Type to find a table…", "Lean.MutedBrush", 12);
    private readonly ListBox _list = new()
    {
        MaxHeight = 320, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
        Focusable = false, DisplayMemberPath = nameof(Choice.Name),
    };
    private readonly Popup _popup;
    private IReadOnlyList<Choice> _choices = [];
    private int? _shown;
    private bool _quiet;

    public TablePicker()
    {
        _hint.Margin = new Thickness(10, 0, 0, 0);
        _hint.IsHitTestVisible = false;
        Children.Add(_box);
        Children.Add(_hint);

        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        _list.ItemContainerStyle = ItemStyle();
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_list, (DependencyObject)e.OriginalSource) is ListBoxItem { Content: Choice c }) Take(c);
        };
        _popup = new Popup
        {
            Child = EditorPopups.Frame(_list, new Thickness(3)),
            PlacementTarget = _box,
            Placement = PlacementMode.Bottom,
            AllowsTransparency = true,
            StaysOpen = false,
            Focusable = false,
        };

        _box.GotKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(_box.SelectAll); // click in, then type over the text
        _box.TextChanged += (_, _) => { UpdateHint(); if (!_quiet) Typed(); };
        _box.PreviewKeyDown += OnKey;
        _box.LostKeyboardFocus += (_, e) =>
        {
            // The clear (×) button is in the box. A focus move to the button is not a move out of the picker. Thus, the cleared
            // box stays empty (and lists all tables). It does not get the current table back.
            if (e.NewFocus is DependencyObject to && _box.IsAncestorOf(to)) return;
            if (!_list.IsMouseOver) Restore();
        };
        UpdateHint();
    }

    /// <summary>The user selected a table (Enter or a click).</summary>
    public event EventHandler<int>? Picked;

    public void SetTables(IEnumerable<Choice> choices)
    {
        _choices = choices.ToList();
        Show(_shown);
    }

    /// <summary>Shows <paramref name="id"/> as the current table (empty if null) and does not raise <see cref="Picked"/>.</summary>
    public void Show(int? id)
    {
        _shown = id;
        SetText(_choices.FirstOrDefault(c => c.Id == id)?.Name ?? "");
        _popup.IsOpen = false;
    }

    /// <summary>
    /// The tables whose name contains <paramref name="text"/> (in upper or lower case). First come the names where the
    /// text starts the table part (after the
    /// schema), then the other names, each group in alphabetical sequence. A maximum of <paramref name="max"/>. Pure.
    /// </summary>
    public static IReadOnlyList<Choice> Matches(IEnumerable<Choice> choices, string text, int max = MaxShown)
    {
        text = text.Trim();
        if (text.Length == 0) return choices.Take(max).ToList();
        static string TablePart(string name) => name[(name.IndexOf('.') + 1)..];
        return choices
            .Where(c => c.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => TablePart(c.Name).StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToList();
    }

    private void Typed()
    {
        var matches = Matches(_choices, _box.Text);
        _list.ItemsSource = matches;
        _list.SelectedIndex = matches.Count > 0 ? 0 : -1;
        _popup.MinWidth = _box.ActualWidth;
        _popup.IsOpen = _box.IsKeyboardFocusWithin && matches.Count > 0;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _popup.IsOpen: Move(1); break;
            case Key.Up when _popup.IsOpen: Move(-1); break;
            case Key.Down: Typed(); break; // open the list for the text in the box
            case Key.Enter:
                if (_list.SelectedItem is Choice c) Take(c); else Restore();
                break;
            case Key.Escape: Restore(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Move(int by)
    {
        if (_list.Items.Count == 0) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + by, 0, _list.Items.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private void Take(Choice choice)
    {
        Show(choice.Id);
        Picked?.Invoke(this, choice.Id);
    }

    private void Restore() => Show(_shown);

    private void SetText(string text)
    {
        _quiet = true;
        try { _box.Text = text; }
        finally { _quiet = false; }
    }

    private void UpdateHint() => _hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The rows of the autocomplete list: hover and selection in the colours of the theme.</summary>
    private static Style ItemStyle()
    {
        var bg = new FrameworkElementFactory(typeof(Border), "Bg");
        bg.SetValue(Border.PaddingProperty, new Thickness(8, 3, 8, 3));
        bg.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        bg.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
        bg.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = bg };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Lean.RaisedBg"), "Bg"));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Lean.SelectionBrush"), "Bg"));
        template.Triggers.Add(hover);
        template.Triggers.Add(selected);

        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(FocusableProperty, false));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Lean.TextBrush")));
        style.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }
}
