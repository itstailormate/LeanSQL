using System.ComponentModel;
using System.Windows;
using LeanSQL.Builder;

namespace LeanSQL.Views.Builder;

/// <summary>One output column in the right panel: a source column or a calculated expression, its aggregate and its alias.</summary>
public sealed class OutputRow : INotifyPropertyChanged
{
    private readonly Action _changed;
    private readonly Action _groupingChanged;

    /// <param name="changed">Text edits: update the SQL.</param>
    /// <param name="groupingChanged">A new aggregate can group the full block: update all items.</param>
    public OutputRow(OutputColumn model, bool grouped, Action changed, Action groupingChanged)
    {
        Model = model;
        Aggregates = Operators.ForOutputs(grouped);
        _changed = changed;
        _groupingChanged = groupingChanged;
    }

    public OutputColumn Model { get; }

    public string Label => Model.Case is { } c ? SqlGenerator.CaseSummary(c) : Model.Ref?.ToString() ?? "";
    public Visibility CaseVisibility => Model.Case != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LabelVisibility => Model.IsCalculated ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ExpressionVisibility => Model.IsCalculated ? Visibility.Visible : Visibility.Collapsed;

    public string Expression
    {
        get => Model.Expression;
        set { Model.Expression = value ?? ""; _changed(); }
    }

    public string? Alias
    {
        get => Model.Alias;
        set { Model.Alias = value; _changed(); }
    }

    public IReadOnlyList<AggregateChoice> Aggregates { get; }

    public Aggregate Agg
    {
        get => Model.Agg;
        set
        {
            if (Model.Agg == value) return;
            Model.Agg = value;
            _groupingChanged();
        }
    }

    // Without this event, WPF keeps the row in memory after its window closes.
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
}

/// <summary>A selection in the sort dropdown: an output column of the result, or (if permitted) a source column.</summary>
public sealed record SortTarget(string Text, OutputColumn? Output, ColumnRef? Column)
{
    public override string ToString() => Text;
}

/// <summary>One ORDER BY item in the right panel.</summary>
public sealed class SortRow : INotifyPropertyChanged
{
    private readonly Action _changed;

    public SortRow(SortItem model, IReadOnlyList<SortTarget> choices, Action changed)
    {
        Model = model;
        Choices = choices;
        _changed = changed;
    }

    public SortItem Model { get; }
    public IReadOnlyList<SortTarget> Choices { get; }

    public SortTarget? Target
    {
        get => Choices.FirstOrDefault(c => c.Output != null ? c.Output == Model.Output : Model.Output == null && c.Column == Model.Column);
        set
        {
            if (value == null) return;
            Model.Output = value.Output;
            Model.Column = value.Column;
            _changed();
        }
    }

    public string Direction => Model.Descending ? "DESC" : "ASC";

    /// <summary>A sort expression that an import kept as written. The user edits it as SQL. The user does not select it.</summary>
    public Visibility RawVisibility => Model.Raw != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PickersVisibility => Model.Raw != null ? Visibility.Collapsed : Visibility.Visible;

    public string Raw
    {
        get => Model.Raw ?? "";
        set { Model.Raw = value ?? ""; _changed(); }
    }

    public void ToggleDirection()
    {
        Model.Descending = !Model.Descending;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Direction)));
        _changed();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
