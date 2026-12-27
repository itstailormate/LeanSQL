using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LeanSQL.Builder;
using LeanSQL.Services;
using Condition = LeanSQL.Builder.Condition; // not System.Windows.Condition

namespace LeanSQL.Views.Builder;

public enum JoinDialogResult { Cancel, Apply, Remove }

/// <summary>Edits one join: its type and its conditions. It operates on a copy. The caller applies it.</summary>
public partial class JoinDialog : Window
{
    private readonly Query _query;
    private readonly Join _join;
    private JoinDialogResult _result = JoinDialogResult.Cancel;

    private JoinDialog(Query query, Join join, bool canRemove)
    {
        InitializeComponent();
        Theme.Attach(this);
        KeepOnScreen.Attach(this);
        VariableSuggest.SetQuery(this, query);
        _query = query;
        _join = join;
        Subtitle.Text = $"{join.First.DisplayName} ({join.First.Alias})  ⟷  {join.Second.DisplayName} ({join.Second.Alias})";
        RemoveButton.Visibility = canRemove ? Visibility.Visible : Visibility.Collapsed;

        (join.Kind switch
        {
            JoinKind.Left => KindLeft,
            JoinKind.Right => KindRight,
            JoinKind.Full => KindFull,
            _ => KindInner
        }).IsChecked = true;

        RenderRows();
        UpdateHelpAndPreview();
    }

    /// <summary>Shows the dialog. On Apply, <paramref name="join"/> contains the edited join.</summary>
    public static JoinDialogResult Show(Window? owner, Query query, Join join, bool canRemove)
    {
        var dlg = new JoinDialog(query, join, canRemove);
        if (owner is { IsVisible: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
        return dlg._result;
    }

    /// <summary>The columns of the two joined tables. An ON clause can use only these columns here.</summary>
    private IReadOnlyList<ColumnRef> JoinColumns =>
        new[] { _join.First, _join.Second }.Distinct()
            .SelectMany(t => t.Columns.Select(c => new ColumnRef(t, c.Name))).ToList();

    private void RenderRows()
    {
        var columns = JoinColumns;
        ConditionsList.ItemsSource = _join.Conditions
            .Select<Condition, ConditionRow>((c, i) => c switch
            {
                SqlCondition sql => new SqlConditionRow(sql, UpdateHelpAndPreview) { IsFirst = i == 0 },
                ColumnCondition comparison => new JoinConditionRow(comparison, columns, UpdateHelpAndPreview) { IsFirst = i == 0 },
                _ => throw new InvalidOperationException("An ON clause has no subselect conditions.")
            })
            .ToList();
    }

    private JoinKind SelectedKind =>
        KindLeft.IsChecked == true ? JoinKind.Left :
        KindRight.IsChecked == true ? JoinKind.Right :
        KindFull.IsChecked == true ? JoinKind.Full :
        JoinKind.Inner;

    private void UpdateHelpAndPreview()
    {
        if (Preview == null) return; // radio buttons raise Checked during InitializeComponent
        _join.Kind = SelectedKind;
        KindHelp.Text = _join.Kind switch
        {
            JoinKind.Left => $"Every row of {_join.First.Alias}, plus the matching rows of {_join.Second.Alias} (NULL where none match).",
            JoinKind.Right => $"Every row of {_join.Second.Alias}, plus the matching rows of {_join.First.Alias} (NULL where none match).",
            JoinKind.Full => "Every row of both tables, matched up where the conditions hold.",
            _ => "Only rows that have a match in both tables."
        };
        Preview.Text = $"{_join.First.DisplayName} AS {_join.First.Alias}\n" +
                       SqlGenerator.JoinClause(_query, _join.Kind, _join.Second, _join.Conditions);
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void Kind_Checked(object sender, RoutedEventArgs e) => UpdateHelpAndPreview();

    private void Connector_Click(object sender, RoutedEventArgs e) =>
        ((sender as FrameworkElement)?.DataContext as ConditionRow)?.ToggleConnector();

    private void AddColumnCondition_Click(object sender, RoutedEventArgs e)
    {
        if (_join.First.Columns.Count == 0 || _join.Second.Columns.Count == 0) return;
        _join.Conditions.Add(new ColumnCondition
        {
            Left = new ColumnRef(_join.Second, _join.Second.Columns[0].Name),
            RightColumn = new ColumnRef(_join.First, _join.First.Columns[0].Name)
        });
        RenderRows();
        UpdateHelpAndPreview();
    }

    private void AddValueCondition_Click(object sender, RoutedEventArgs e)
    {
        if (_join.Second.Columns.Count == 0) return;
        _join.Conditions.Add(new ColumnCondition { Left = new ColumnRef(_join.Second, _join.Second.Columns[0].Name) });
        RenderRows();
        UpdateHelpAndPreview();
    }

    private void AddCollation_Click(object sender, RoutedEventArgs e) =>
        ((sender as FrameworkElement)?.DataContext as JoinConditionRow)?.ShowCollation(true);

    private void RemoveCollation_Click(object sender, RoutedEventArgs e) =>
        ((sender as FrameworkElement)?.DataContext as JoinConditionRow)?.ShowCollation(false);

    private void RemoveCondition_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ConditionRow row) return;
        _join.Conditions.Remove(row.Model);
        RenderRows();
        UpdateHelpAndPreview();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        UpdateHelpAndPreview();
        if (_join.Conditions.Count == 0)
        {
            ErrorText.Text = "A join needs at least one condition. Add one, or use Remove join.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        _result = JoinDialogResult.Apply;
        Close();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        _result = JoinDialogResult.Remove;
        Close();
    }
}
