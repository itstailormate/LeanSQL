using System.Windows;
using LeanSQL.Builder;
using LeanSQL.Services;

namespace LeanSQL.Views.Builder;

public enum CaseDialogResult { Cancel, Apply, Remove }

/// <summary>
/// Edits one CASE column: its WHEN parts (each with one or more conditions joined by AND / OR, and a
/// THEN value), ELSE and the column name. It operates on a copy. The caller applies it.
/// </summary>
public partial class CaseDialog : Window
{
    private readonly Query _query;
    private readonly QueryBlock _block;
    private readonly CaseExpression _case;
    private CaseDialogResult _result = CaseDialogResult.Cancel;

    private CaseDialog(Query query, QueryBlock block, CaseExpression draft, string? alias, bool canRemove)
    {
        _query = query;
        _block = block;
        _case = draft;
        InitializeComponent();
        Theme.Attach(this);
        KeepOnScreen.Attach(this);
        VariableSuggest.SetQuery(this, query);
        RemoveButton.Visibility = canRemove ? Visibility.Visible : Visibility.Collapsed;
        ElseBox.Text = draft.Else;
        AliasBox.Text = alias ?? "";
        RenderLegs();
        UpdatePreview();
    }

    /// <summary>The column name typed in the dialog. Null if the user did not type a name.</summary>
    public string? Alias => AliasBox.Text.Trim() is { Length: > 0 } a ? a : null;

    /// <summary>
    /// Shows the dialog. On Apply, <paramref name="draft"/> contains the edited CASE and <paramref name="alias"/>
    /// contains its name.
    /// </summary>
    public static CaseDialogResult Show(Window? owner, Query query, QueryBlock block, CaseExpression draft, ref string? alias, bool canRemove)
    {
        var dlg = new CaseDialog(query, block, draft, alias, canRemove);
        if (owner is { IsVisible: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
        if (dlg._result == CaseDialogResult.Apply) alias = dlg.Alias;
        return dlg._result;
    }

    /// <summary>A new condition on the first column of the block. Null if the block has no sources.</summary>
    public static ColumnCondition? NewCondition(QueryBlock block) =>
        block.AllColumns().FirstOrDefault() is { } first ? new ColumnCondition { Left = first } : null;

    private void RenderLegs()
    {
        var tables = _block.Tables.ToList();
        LegsList.ItemsSource = _case.Legs.Select((leg, i) => new CaseLegRow(leg, i, tables, UpdatePreview)).ToList();
    }

    private void UpdatePreview()
    {
        var sql = SqlGenerator.CaseText(_query, _case);
        Preview.Text = Alias is { } alias ? $"{sql} AS {SqlGenerator.Name(alias)}" : sql;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void AddLeg_Click(object sender, RoutedEventArgs e)
    {
        if (NewCondition(_block) is not { } condition) return;
        _case.Legs.Add(new CaseLeg { When = { condition } });
        RenderLegs();
        UpdatePreview();
    }

    private void RemoveLeg_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CaseLegRow row) return;
        _case.Legs.Remove(row.Model);
        RenderLegs();
        UpdatePreview();
    }

    private void AddCondition_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CaseLegRow row || NewCondition(_block) is not { } condition) return;
        row.Model.When.Add(condition);
        RenderLegs();
        UpdatePreview();
    }

    private void RemoveCondition_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CaseConditionRow row) return;
        row.Leg.When.RemoveAll(c => c == row.Model);
        RenderLegs();
        UpdatePreview();
    }

    private void Connector_Click(object sender, RoutedEventArgs e) =>
        ((sender as FrameworkElement)?.DataContext as CaseConditionRow)?.ToggleConnector();

    private void Else_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _case.Else = ElseBox.Text;
        UpdatePreview();
    }

    private void Alias_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdatePreview();

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        UpdatePreview();
        string? problem =
            _case.Legs.Count == 0 ? "A CASE column needs at least one WHEN leg." :
            _case.Legs.Any(l => l.When.Count == 0) ? "Every WHEN leg needs at least one condition. Add one, or remove the leg." :
            null;
        if (problem != null)
        {
            ErrorText.Text = problem;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        _result = CaseDialogResult.Apply;
        Close();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        _result = CaseDialogResult.Remove;
        Close();
    }
}
