using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;

namespace LeanSQL.Views.Editing;

/// <summary>
/// The autocomplete list: a themed popup below the word that the user types, with a side panel that describes
/// the selected entry (the syntax of a function, the source of a column). It never takes the keyboard
/// focus. <see cref="SqlCompletion"/> moves the selection and inserts the entry.
/// </summary>
public sealed class CompletionPopup
{
    private readonly Popup _popup;
    private readonly ListBox _list;
    private readonly Border _detail;

    public CompletionPopup(UIElement target, FontFamily font, double fontSize)
    {
        _list = (ListBox)XamlReader.Parse(ListXaml);
        _list.FontFamily = font;
        _list.FontSize = fontSize;
        _list.SelectionChanged += (_, _) => ShowDetail();
        _list.MouseDoubleClick += (_, e) =>
        {
            if (Selected is { } entry) Chosen?.Invoke(this, entry);
            e.Handled = true;
        };

        _detail = new Border { Width = 280, Padding = new Thickness(12, 8, 12, 8), BorderThickness = new Thickness(1, 0, 0, 0) };
        _detail.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");

        var row = new DockPanel();
        DockPanel.SetDock(_detail, Dock.Right);
        row.Children.Add(_detail);
        row.Children.Add(_list);

        _popup = new Popup
        {
            Child = EditorPopups.Frame(row, new Thickness(3)),
            PlacementTarget = target,
            Placement = PlacementMode.Relative,
            AllowsTransparency = true,
            StaysOpen = true,
            Focusable = false
        };
    }

    /// <summary>The user double-clicked an entry.</summary>
    public event EventHandler<CompletionEntry>? Chosen;

    public bool IsOpen => _popup.IsOpen;
    public CompletionEntry? Selected => _list.SelectedItem as CompletionEntry;

    /// <summary>
    /// Shows the entries at a point of the target (the bottom-left corner of the word). The selection stays if its entry is still in
    /// the list. If not, the first entry gets it. <paramref name="select"/> gets it in all cases.
    /// </summary>
    public void Show(IReadOnlyList<CompletionEntry> entries, Point at, CompletionEntry? select = null)
    {
        var keep = select ?? Selected;
        _list.ItemsSource = entries;
        _list.SelectedItem = keep != null && entries.Contains(keep) ? keep : entries.FirstOrDefault();
        _list.ScrollIntoView(_list.SelectedItem);
        _popup.HorizontalOffset = at.X - 26; // the type mark is to the left of the text
        _popup.VerticalOffset = at.Y + 2;
        _popup.IsOpen = true;
    }

    public void Hide() => _popup.IsOpen = false;

    /// <summary>Moves the selection by <paramref name="by"/> entries (a page is approximately 12). It stops at the ends.</summary>
    public void Move(int by)
    {
        if (_list.Items.Count == 0) return;
        var index = Math.Clamp(_list.SelectedIndex + by, 0, _list.Items.Count - 1);
        _list.SelectedIndex = index;
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private void ShowDetail()
    {
        if (Selected is not { } entry)
        {
            _detail.Child = null;
            return;
        }
        if (entry.Function is { } function)
        {
            _detail.Child = EditorPopups.SignatureView(function, current: -1, describe: true);
            return;
        }
        var panel = new StackPanel();
        var title = new TextBlock { Text = entry.Label, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, FontFamily = _list.FontFamily };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Lean.TextBrush");
        var detail = new TextBlock { Text = entry.Detail, Margin = new Thickness(0, 4, 0, 0), FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
        panel.Children.Add(title);
        panel.Children.Add(detail);
        _detail.Child = panel;
    }

    /// <summary>A compact, themed list. It cannot get the focus. Thus, the editor keeps the caret.</summary>
    private const string ListXaml = """
        <ListBox xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                 Width="320" MaxHeight="276" BorderThickness="0" Background="Transparent" Focusable="False"
                 ScrollViewer.HorizontalScrollBarVisibility="Disabled"
                 VirtualizingPanel.IsVirtualizing="True" VirtualizingPanel.VirtualizationMode="Recycling">
            <ListBox.ItemContainerStyle>
                <Style TargetType="ListBoxItem">
                    <Setter Property="Focusable" Value="False" />
                    <Setter Property="Foreground" Value="{DynamicResource Lean.TextBrush}" />
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="ListBoxItem">
                                <Border x:Name="Bg" Background="Transparent" Padding="6,2" CornerRadius="3">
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
                        <TextBlock Text="{Binding Mark}" Width="18" Foreground="{Binding MarkBrush}" />
                        <TextBlock DockPanel.Dock="Right" Text="{Binding KindText}" FontSize="10.5" Margin="8,0,0,0"
                                   VerticalAlignment="Center" Foreground="{DynamicResource Lean.MutedBrush}" />
                        <TextBlock Text="{Binding Label}" TextTrimming="CharacterEllipsis" />
                    </DockPanel>
                </DataTemplate>
            </ListBox.ItemTemplate>
        </ListBox>
        """;
}
