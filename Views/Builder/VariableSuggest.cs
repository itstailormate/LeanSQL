using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using LeanSQL.Builder;
using LeanSQL.Views.Editing;

namespace LeanSQL.Views.Builder;

/// <summary>What a text box holds, for the list of variables.</summary>
public enum VariableBoxKind { None, Value, Sql }

/// <summary>
/// The list of variables that opens when the user types @ in a text box of Visual Query. Set <c>VariableSuggest.Box</c> on the text
/// box, and <c>VariableSuggest.Query</c> on the tab or the dialog. The keyboard focus stays in the text box.
/// </summary>
public static class VariableSuggest
{
    public static readonly DependencyProperty QueryProperty = DependencyProperty.RegisterAttached("Query", typeof(Query),
        typeof(VariableSuggest), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static Query? GetQuery(DependencyObject o) => (Query?)o.GetValue(QueryProperty);
    public static void SetQuery(DependencyObject o, Query? value) => o.SetValue(QueryProperty, value);

    public static readonly DependencyProperty BoxProperty = DependencyProperty.RegisterAttached("Box", typeof(VariableBoxKind),
        typeof(VariableSuggest), new PropertyMetadata(VariableBoxKind.None, OnBoxChanged));

    public static VariableBoxKind GetBox(DependencyObject o) => (VariableBoxKind)o.GetValue(BoxProperty);
    public static void SetBox(DependencyObject o, VariableBoxKind value) => o.SetValue(BoxProperty, value);

    // Only one text box has the focus. Thus, one list is sufficient.
    private static Popup? _popup;
    private static ListBox? _list;
    private static TextBox? _owner; // the box of the open list
    private static int _start;
    private static bool _inserting;

    private static void OnBoxChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not TextBox box || (VariableBoxKind)e.OldValue != VariableBoxKind.None) return;
        box.TextChanged += (_, _) =>
        {
            // The caret gets its new position after this event.
            if (box.IsKeyboardFocused && !_inserting) box.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Update(box));
        };
        box.SelectionChanged += (_, _) => { if (_owner == box && !_inserting) Update(box); };
        box.PreviewKeyDown += (_, args) => args.Handled |= _owner == box && Press(args.Key);
        box.LostKeyboardFocus += (_, _) => Hide(box);
        box.Unloaded += (_, _) => Hide(box);
    }

    private static void Update(TextBox box)
    {
        if (!box.IsKeyboardFocused || GetQuery(box) is not { } query) return;
        var row = box.DataContext as VariableRow;
        var type = row?.Type ?? (box.DataContext as ComparisonRow)?.ValueType ?? "";
        var isSql = GetBox(box) == VariableBoxKind.Sql || row?.Model.HasPlainType == true;
        var match = box.SelectionLength > 0 ? null : VariableChoices.For(
            VariableChoices.Of(query.Variables, row?.Model), box.Text, box.CaretIndex, isSql, type);
        if (match == null) Hide(box);
        else Show(box, match);
    }

    private static void Show(TextBox box, VariableMatch match)
    {
        if (_popup == null) Create();
        var keep = _owner == box ? _list!.SelectedItem as VariableChoice : null;
        _owner = box;
        _start = match.Start;
        _list!.ItemsSource = match.Choices;
        _list.SelectedItem = keep != null && match.Choices.Contains(keep) ? keep : match.Choices[0];
        _list.Width = Math.Max(220, box.ActualWidth);
        _popup!.PlacementTarget = box;
        _popup.IsOpen = true;
    }

    private static void Hide(TextBox box)
    {
        if (_owner != box) return;
        _owner = null;
        if (_popup != null) _popup.IsOpen = false;
    }

    /// <summary>A key while the list is open. True if the list used it. Then a dialog does not see Enter or Esc.</summary>
    private static bool Press(Key key)
    {
        switch (key)
        {
            case Key.Down or Key.Up:
                _list!.SelectedIndex = Math.Clamp(_list.SelectedIndex + (key == Key.Down ? 1 : -1), 0, _list.Items.Count - 1);
                _list.ScrollIntoView(_list.SelectedItem);
                return true;
            case Key.Enter or Key.Tab:
                Insert(_list!.SelectedItem as VariableChoice);
                return true;
            case Key.Escape:
                Hide(_owner!);
                return true;
            default:
                return false;
        }
    }

    private static void Insert(VariableChoice? choice)
    {
        if (_owner is not { } box || choice == null) return;
        _inserting = true;
        try
        {
            var caret = box.CaretIndex;
            box.Text = box.Text[.._start] + choice.Name + box.Text[caret..];
            box.CaretIndex = _start + choice.Name.Length;
        }
        finally
        {
            _inserting = false;
        }
        Hide(box);
    }

    private static void Create()
    {
        _list = (ListBox)XamlReader.Parse(ListXaml);
        _list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // The scroll bar has no choice as its data. It must still get the click.
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not VariableChoice choice) return;
            Insert(choice);
            e.Handled = true;
        };
        _popup = new Popup
        {
            Child = EditorPopups.Frame(_list, new Thickness(3)),
            Placement = PlacementMode.Bottom,
            VerticalOffset = 2,
            AllowsTransparency = true,
            StaysOpen = true,
            Focusable = false
        };
    }

    private const string ListXaml = """
        <ListBox xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                 MaxHeight="220" BorderThickness="0" Background="Transparent" Focusable="False" FontSize="12"
                 FontFamily="Cascadia Mono, Consolas, Courier New"
                 ScrollViewer.HorizontalScrollBarVisibility="Disabled">
            <ListBox.ItemContainerStyle>
                <Style TargetType="ListBoxItem">
                    <Setter Property="Focusable" Value="False" />
                    <Setter Property="Foreground" Value="{DynamicResource Lean.TextBrush}" />
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="ListBoxItem">
                                <Border x:Name="Bg" Background="Transparent" Padding="8,4" CornerRadius="3">
                                    <ContentPresenter />
                                </Border>
                                <ControlTemplate.Triggers>
                                    <Trigger Property="IsMouseOver" Value="True">
                                        <Setter TargetName="Bg" Property="Background" Value="{DynamicResource Lean.RaisedBg}" />
                                    </Trigger>
                                    <Trigger Property="IsSelected" Value="True">
                                        <Setter TargetName="Bg" Property="Background" Value="{DynamicResource Lean.SelectionBrush}" />
                                    </Trigger>
                                </ControlTemplate.Triggers>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
            </ListBox.ItemContainerStyle>
            <ListBox.ItemTemplate>
                <DataTemplate>
                    <DockPanel>
                        <TextBlock DockPanel.Dock="Right" Text="{Binding Type}" FontSize="11" Margin="10,0,0,0" VerticalAlignment="Center"
                                   Foreground="{DynamicResource Lean.MutedBrush}" />
                        <TextBlock Text="{Binding Name}" TextTrimming="CharacterEllipsis" />
                    </DockPanel>
                </DataTemplate>
            </ListBox.ItemTemplate>
        </ListBox>
        """;
}
