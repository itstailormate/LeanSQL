using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeanSQL.Builder;

namespace LeanSQL.Views.Builder;

/// <summary>The VARIABLES section of the right panel. It belongs to the full query, not to the selected block.</summary>
public partial class SidePanel
{
    private IReadOnlyList<VariableRow> _variableRows = Array.Empty<VariableRow>();
    private QueryVariable? _addedVariable; // its name box gets the focus when it shows

    private void RenderVariables()
    {
        var variables = _query.Variables;
        if (_variableRows.Select(r => r.Model).SequenceEqual(variables.Items))
        {
            // The same rows stay. Thus, a box keeps the focus when the user goes to it from a name that changed.
            foreach (var row in _variableRows) row.Reload();
        }
        else
        {
            _variableRows = variables.Items.Select(v => new VariableRow(_query, v, RaiseSqlChanged, _query.NotifyChanged)).ToList();
            VariablesList.ItemsSource = _variableRows;
        }

        VariablesTitle.Text = Titled("VARIABLES", variables.Items.Count);
        if (SetupBox.Text != variables.Setup) SetupBox.Text = variables.Setup;
        ShowSetupProblem();
        SetupPanel.Visibility = variables.Setup.Trim().Length > 0 || SetupWarning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The SQL changed: tells again which variables are not used, and what is wrong with their values.</summary>
    public void RefreshVariables()
    {
        foreach (var row in _variableRows) row.Refresh();
        ShowSetupProblem();
    }

    private void ShowSetupProblem()
    {
        SetupWarning.Text = VariableRules.SetupProblem(_query) ?? "";
        SetupWarning.Visibility = SetupWarning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddVariable_Click(object sender, RoutedEventArgs e)
    {
        _addedVariable = new QueryVariable { Name = VariableRules.NewName(_query.Variables) };
        _query.Variables.Items.Add(_addedVariable);
        _query.NotifyChanged();
    }

    private void VariableName_Loaded(object sender, RoutedEventArgs e)
    {
        if (_addedVariable == null || RowOf<VariableRow>(sender)?.Model != _addedVariable || sender is not TextBox box) return;
        _addedVariable = null;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>Enter sets the name, the same as when the user leaves the box.</summary>
    private void VariableName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    private void MoveVariable(object sender, int by)
    {
        if (RowOf<VariableRow>(sender)?.Model is not { } variable) return;
        var items = _query.Variables.Items;
        var i = items.IndexOf(variable);
        var j = i + by;
        if (i < 0 || j < 0 || j >= items.Count) return;
        (items[i], items[j]) = (items[j], items[i]);
        _query.NotifyChanged();
    }

    private void VariableUp_Click(object sender, RoutedEventArgs e) => MoveVariable(sender, -1);
    private void VariableDown_Click(object sender, RoutedEventArgs e) => MoveVariable(sender, +1);

    /// <summary>
    /// A variable that the query uses stays. Without its declaration, a value box with its name becomes a text, and the query
    /// returns different rows with no error.
    /// </summary>
    private void VariableRemove_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf<VariableRow>(sender)?.Model is not { } variable) return;
        if (VariableUses.Of(_query, variable.Name) is { Count: > 0 } places)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, $"{variable.Name} is still used",
                $"Change these first, then remove it:\n\n{string.Join("\n", places.Select(p => "• " + p))}");
            return;
        }
        _query.Variables.Items.Remove(variable);
        _query.NotifyChanged();
    }

    private void Setup_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SetupBox.Text == _query.Variables.Setup) return;
        _query.Variables.Setup = SetupBox.Text;
        RaiseSqlChanged();
    }
}
