using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using LeanSQL.Builder;
using Condition = LeanSQL.Builder.Condition; // not System.Windows.Condition

namespace LeanSQL.Views.Builder;

/// <summary>
/// One editable condition on screen. Edits go straight into the <see cref="Condition"/>, and the
/// row tells the screen which parts to show, so a change never has to rebuild the list (which used
/// to recreate the dropdowns while they were opening).
/// </summary>
public abstract class ConditionRowBase : INotifyPropertyChanged
{
    private readonly Action _changed;

    protected ConditionRowBase(Condition model, Action changed)
    {
        Model = model;
        _changed = changed;
    }

    public Condition Model { get; }

    public CompareOp Op
    {
        get => Model.Op;
        set
        {
            if (Model.Op == value) return;
            Model.Op = value;
            OnOpChanged();
            Changed();
            Raise(nameof(ValueVisibility));
            Raise(nameof(Value2Visibility));
        }
    }

    /// <summary>Lets a row react to a new operator before the owner refreshes.</summary>
    protected virtual void OnOpChanged() { }

    public string Value
    {
        get => Model.Value;
        set { Model.Value = value ?? ""; Changed(); }
    }

    public string Value2
    {
        get => Model.Value2;
        set { Model.Value2 = value ?? ""; Changed(); }
    }

    public virtual Visibility ValueVisibility =>
        IsRaw || Model.Op is CompareOp.IsNull or CompareOp.IsNotNull || Model.UsesSubquery ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>A condition kept as written by an import: edited as SQL instead of with the pickers.</summary>
    public bool IsRaw => Model.Raw != null;
    public Visibility RawVisibility => IsRaw ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PickersVisibility => IsRaw ? Visibility.Collapsed : Visibility.Visible;

    public string Raw
    {
        get => Model.Raw ?? "";
        set { Model.Raw = value ?? ""; Changed(); }
    }

    public Visibility Value2Visibility => Model.Op == CompareOp.Between ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>AND / OR before this condition, switched by clicking (a dropdown was too wide for the space).</summary>
    public string Connector
    {
        get => Model.Connector;
        set { Model.Connector = value; Changed(); }
    }

    public void ToggleConnector() => Connector = Connector == "AND" ? "OR" : "AND";

    /// <summary>Tell the owner to refresh its SQL, and the screen that this property changed.</summary>
    protected void Changed([CallerMemberName] string? property = null)
    {
        _changed();
        Raise(property);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise(string? property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

/// <summary>A condition on one column of the block: pick the source first, then one of its columns.</summary>
public abstract class ColumnConditionRow : ConditionRowBase
{
    protected ColumnConditionRow(Condition model, IReadOnlyList<BuilderTable> tables, Action changed) : base(model, changed) =>
        Tables = tables;

    public IReadOnlyList<BuilderTable> Tables { get; }

    public BuilderTable Table
    {
        get => Model.Left.Table;
        set
        {
            // null: the list is being swapped; no columns: an empty CTE or subquery
            if (value == null || value == Model.Left.Table || value.Columns.Count == 0) return;
            Model.Left = new ColumnRef(value, value.Columns[0].Name);
            Changed();
            Raise(nameof(ColumnNames));
            Raise(nameof(Column));
        }
    }

    public IReadOnlyList<string> ColumnNames => Model.Left.Table.Columns.Select(c => c.Name).ToList();

    public string Column
    {
        get => Model.Left.Column;
        set
        {
            if (value == null || value == Model.Left.Column) return;
            Model.Left = new ColumnRef(Model.Left.Table, value);
            Changed();
        }
    }
}

/// <summary>A WHERE filter: a value comparison, or IN / EXISTS with a subquery.</summary>
public sealed class FilterRow : ColumnConditionRow
{
    private readonly Func<QueryBlock> _newSubquery;

    public FilterRow(Condition model, IReadOnlyList<BuilderTable> tables, Action changed, Func<QueryBlock> newSubquery)
        : base(model, tables, changed) => _newSubquery = newSubquery;

    public IReadOnlyList<OperatorChoice> Operators => global::LeanSQL.Builder.Operators.ForFilters;

    protected override void OnOpChanged()
    {
        if (Model.UsesSubquery) Model.Subquery ??= _newSubquery();
        else Model.Subquery = null;
        Raise(nameof(SubqueryVisibility));
        Raise(nameof(ColumnVisibility));
    }

    public Visibility SubqueryVisibility => Model.UsesSubquery ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>EXISTS doesn't compare a column.</summary>
    public Visibility ColumnVisibility =>
        IsRaw || Model.Op is CompareOp.Exists or CompareOp.NotExists ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>A HAVING filter: an aggregate of a column (or the grouped column) compared with a value.</summary>
public sealed class HavingRow : ColumnConditionRow
{
    public HavingRow(Condition model, IReadOnlyList<BuilderTable> tables, Action changed) : base(model, tables, changed) { }

    public IReadOnlyList<OperatorChoice> Operators => global::LeanSQL.Builder.Operators.ForValues;
    public IReadOnlyList<AggregateChoice> Aggregates => global::LeanSQL.Builder.Operators.ForHaving;

    public Aggregate Agg
    {
        get => Model.Agg;
        set { if (Model.Agg != value) { Model.Agg = value; Changed(); } }
    }
}

/// <summary>A condition of a CASE column's WHEN leg: a column of the block compared with a value.</summary>
public sealed class CaseConditionRow : ColumnConditionRow
{
    public CaseConditionRow(Condition model, CaseLeg leg, bool isFirst, IReadOnlyList<BuilderTable> tables, Action changed)
        : base(model, tables, changed)
    {
        Leg = leg;
        IsFirst = isFirst;
    }

    public CaseLeg Leg { get; }
    public bool IsFirst { get; }
    public IReadOnlyList<OperatorChoice> Operators => global::LeanSQL.Builder.Operators.ForValues;
}

/// <summary>A WHEN leg in the CASE dialog: its conditions and its THEN value.</summary>
public sealed class CaseLegRow
{
    private readonly Action _changed;

    public CaseLegRow(CaseLeg model, int index, IReadOnlyList<BuilderTable> tables, Action changed)
    {
        Model = model;
        _changed = changed;
        Title = $"WHEN  ·  leg {index + 1}";
        Conditions = model.When.Select((c, i) => new CaseConditionRow(c, model, i == 0, tables, changed)).ToList();
    }

    public CaseLeg Model { get; }
    public string Title { get; }
    public IReadOnlyList<CaseConditionRow> Conditions { get; }

    public string Then
    {
        get => Model.Then;
        set { Model.Then = value ?? ""; _changed(); }
    }
}

/// <summary>A condition in the join dialog: column-to-column or column-to-value.</summary>
public sealed class JoinConditionRow : ConditionRowBase
{
    public JoinConditionRow(Condition model, bool isFirst, IReadOnlyList<ColumnRef> columns, Action changed) : base(model, changed)
    {
        IsFirst = isFirst;
        Columns = columns;
    }

    public bool IsFirst { get; }
    public IReadOnlyList<ColumnRef> Columns { get; }

    public IReadOnlyList<OperatorChoice> Operators =>
        Model.ComparesColumns ? global::LeanSQL.Builder.Operators.ForColumns : global::LeanSQL.Builder.Operators.ForValues;

    public ColumnRef Left
    {
        get => Model.Left;
        set { if (value != null) { Model.Left = value; Changed(); } }
    }

    public ColumnRef? RightColumn
    {
        get => Model.RightColumn;
        set { if (value != null) { Model.RightColumn = value; Changed(); } }
    }

    public Visibility ColumnVisibility => Model.ComparesColumns && !IsRaw ? Visibility.Visible : Visibility.Collapsed;

    public override Visibility ValueVisibility => Model.ComparesColumns ? Visibility.Collapsed : base.ValueVisibility;

    // COLLATE for a column comparison: "+ COLLATE" shows the box, ✕ clears it.
    private bool _collationShown;

    public IReadOnlyList<string> Collations => global::LeanSQL.Builder.Formatting.Collations;

    public string Collation
    {
        get => Model.Collation;
        set { Model.Collation = value ?? ""; Changed(); }
    }

    private bool CollationApplies => Model.ComparesColumns && !IsRaw;
    public Visibility CollationVisibility => CollationApplies && (_collationShown || Model.Collation.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AddCollationVisibility => CollationApplies && CollationVisibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    public void ShowCollation(bool shown)
    {
        _collationShown = shown;
        Collation = shown ? Collations[0] : "";
        Raise(nameof(CollationVisibility));
        Raise(nameof(AddCollationVisibility));
    }
}
