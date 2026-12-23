using System.ComponentModel;
using System.Windows;
using LeanSQL.Builder;

namespace LeanSQL.Views.Builder;

/// <summary>One variable in the right panel. Edits go directly into the <see cref="QueryVariable"/>.</summary>
public sealed class VariableRow : INotifyPropertyChanged
{
    private readonly Query _query;
    private readonly Action _changed;
    private readonly Action _usesChanged;
    private string? _nameProblem;

    /// <param name="changed">Only the SQL changes.</param>
    /// <param name="usesChanged">A new name also changed other texts of the query: update all items.</param>
    public VariableRow(Query query, QueryVariable model, Action changed, Action usesChanged)
    {
        _query = query;
        Model = model;
        _changed = changed;
        _usesChanged = usesChanged;
    }

    public QueryVariable Model { get; }

    /// <summary>
    /// The box sets the name when the user leaves it. All locations that use the variable get the new name. If the name is not
    /// permitted, the old name comes back, and the row tells the reason.
    /// </summary>
    public string Name
    {
        get => Model.Name;
        set
        {
            var name = VariableRules.CleanName(value ?? "");
            _nameProblem = name == null ? $"“{value}” isn't a valid name, so {Model.Name} stays."
                : IsTaken(name) ? $"{name} already exists, so {Model.Name} stays."
                : null;
            if (_nameProblem == null && name != Model.Name)
            {
                if (VariableUses.Rename(_query, Model, name!)) _usesChanged();
                else _changed();
            }
            Raise(nameof(Name));
            Refresh();
        }
    }

    private bool IsTaken(string name) =>
        !string.Equals(name, Model.Name, StringComparison.OrdinalIgnoreCase) && _query.Variables.Declared.Contains(name);

    public IReadOnlyList<string> Types => Formatting.Types;

    public string Type
    {
        get => Model.Type;
        set
        {
            if (value == null || value == Model.Type) return;
            _nameProblem = null;
            Model.Type = value;
            Model.IsUndeclared = false; // the user looked at it
            _changed();
        }
    }

    public string Value
    {
        get => Model.Value;
        set
        {
            _nameProblem = null;
            Model.Value = value ?? "";
            _query.Variables.LeftOut.Remove(Model.Name); // the user looked at it
            _changed();
        }
    }

    public string Warning => _nameProblem ?? VariableRules.Problem(_query.Variables, Model) ?? "";
    public Visibility WarningVisibility => Warning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The variable stays in the SQL. The user decides what to do with it.</summary>
    public Visibility UnusedVisibility => VariableUses.Of(_query, Model.Name).Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The SQL changed: the warnings can be different, also if the change was in a different row or section.</summary>
    public void Refresh()
    {
        Raise(nameof(Warning));
        Raise(nameof(WarningVisibility));
        Raise(nameof(UnusedVisibility));
    }

    /// <summary>The model changed outside this row.</summary>
    public void Reload()
    {
        Raise(nameof(Name));
        Raise(nameof(Type));
        Raise(nameof(Value));
        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
