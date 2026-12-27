using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using LeanSQL.Builder;
using Condition = LeanSQL.Builder.Condition; // not System.Windows.Condition

namespace LeanSQL.Views.Builder;

/// <summary>
/// One editable condition on the screen. Edits go directly into the <see cref="Condition"/>. The
/// row tells the screen which parts to show. Thus, a change never needs a new build of the list. (Before, a new build
/// made the dropdowns again while they opened.) The type of the row selects its template in XAML.
/// </summary>
public abstract class ConditionRow : INotifyPropertyChanged
{
    private readonly Action _changed;

    protected ConditionRow(Condition model, Action changed)
    {
        Model = model;
        _changed = changed;
    }

    public Condition Model { get; protected set; }

    /// <summary>The first condition shows its keyword (ON, WHEN). The later conditions show AND / OR.</summary>
    public bool IsFirst { get; init; }

    /// <summary>AND / OR before this condition. A click changes it (a dropdown was too wide for the space).</summary>
    public string Connector
    {
        get => Model.Connector;
        set { Model.Connector = value; Changed(); }
    }

    public void ToggleConnector() => Connector = Connector == "AND" ? "OR" : "AND";

    /// <summary>Tells the owner to update its SQL, and tells the screen that this property changed.</summary>
    protected void Changed([CallerMemberName] string? property = null)
    {
        _changed();
        Raise(property);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise(string? property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

/// <summary>A condition that the user edits as SQL, not with the pickers.</summary>
public sealed class SqlConditionRow : ConditionRow
{
    private readonly SqlCondition _model;

    public SqlConditionRow(SqlCondition model, Action changed) : base(model, changed) => _model = model;

    public string Sql
    {
        get => _model.Sql;
        set { _model.Sql = value ?? ""; Changed(); }
    }
}

/// <summary>A condition with an operator and one or two values.</summary>
public abstract class ComparisonRow : ConditionRow
{
    protected ComparisonRow(Condition model, ColumnCondition? comparison, Action changed) : base(model, changed) => Comparison = comparison;

    /// <summary>
    /// The comparison that the pickers edit. For a subselect filter, this is not the model: the row keeps it for a change
    /// back to a comparison. Null only if there is no column to compare (an EXISTS filter on sources without known columns).
    /// </summary>
    protected ColumnCondition? Comparison { get; }

    public CompareOp Op
    {
        get => Model is SubqueryCondition s ? s.Op : Comparison?.Op ?? CompareOp.Equal;
        set
        {
            if (Op == value) return;
            if (ChangeOperator(value)) Changed();
            else Raise(nameof(Op));
            Raise(nameof(ValueVisibility));
            Raise(nameof(Value2Visibility));
        }
    }

    /// <summary>Puts the new operator in the model. Returns false if the condition cannot have this operator.</summary>
    protected virtual bool ChangeOperator(CompareOp op)
    {
        if (Comparison == null || op.NeedsSubquery()) return false;
        Comparison.Op = op;
        return true;
    }

    /// <summary>The type of the column that the value is compared with. Empty if the app does not know it.</summary>
    public string ValueType => Comparison is { Left: var left } ? left.Table.Column(left.Column)?.Type ?? "" : "";

    public string Value
    {
        get => Comparison?.Value ?? "";
        set
        {
            if (Comparison == null) return;
            Comparison.Value = value ?? "";
            Changed();
        }
    }

    public string Value2
    {
        get => Comparison?.Value2 ?? "";
        set
        {
            if (Comparison == null) return;
            Comparison.Value2 = value ?? "";
            Changed();
        }
    }

    public virtual Visibility ValueVisibility =>
        Op is CompareOp.IsNull or CompareOp.IsNotNull || Op.NeedsSubquery() ? Visibility.Collapsed : Visibility.Visible;

    public Visibility Value2Visibility => Op == CompareOp.Between ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>A condition on one column of the block. Select the source first, then one of its columns.</summary>
public abstract class ColumnConditionRow : ComparisonRow
{
    protected ColumnConditionRow(Condition model, ColumnCondition? comparison, IReadOnlyList<BuilderTable> tables, Action changed)
        : base(model, comparison, changed) => Tables = tables;

    public IReadOnlyList<BuilderTable> Tables { get; }

    public BuilderTable? Table
    {
        get => Comparison?.Left.Table;
        set
        {
            // null: the list changes now. No columns: an empty CTE or subquery.
            if (value == null || value == Table || value.Columns.Count == 0) return;
            PickColumn(new ColumnRef(value, value.Columns[0].Name));
            Changed();
            Raise(nameof(ColumnNames));
            Raise(nameof(Column));
        }
    }

    public IReadOnlyList<string> ColumnNames => Table?.Columns.Select(c => c.Name).ToList() ?? new List<string>();

    public string? Column
    {
        get => Comparison?.Left.Column;
        set
        {
            if (value == null || value == Column || Table is not { } table) return;
            PickColumn(new ColumnRef(table, value));
            Changed();
        }
    }

    protected virtual void PickColumn(ColumnRef column)
    {
        if (Comparison != null) Comparison.Left = column;
    }
}

/// <summary>
/// A WHERE filter: a value comparison, or IN / EXISTS with a subquery. If the user selects an operator of the other type,
/// the row replaces the condition in the filter list.
/// </summary>
public sealed class FilterRow : ColumnConditionRow
{
    private readonly List<Condition> _filters;
    private readonly Func<QueryBlock> _newSubquery;

    /// <param name="filters">The list that contains <paramref name="model"/>.</param>
    public FilterRow(Condition model, List<Condition> filters, IReadOnlyList<BuilderTable> tables, Action changed, Func<QueryBlock> newSubquery)
        : base(model, ComparisonFor(model, tables), tables, changed)
    {
        _filters = filters;
        _newSubquery = newSubquery;
    }

    private static ColumnCondition? ComparisonFor(Condition model, IReadOnlyList<BuilderTable> tables)
    {
        if (model is ColumnCondition comparison) return comparison;
        var column = (model as SubqueryCondition)?.Column
                     ?? tables.SelectMany(t => t.Columns.Select(c => new ColumnRef(t, c.Name))).FirstOrDefault();
        return column == null ? null : new ColumnCondition { Left = column };
    }

    public IReadOnlyList<OperatorChoice> Operators => global::LeanSQL.Builder.Operators.ForFilters;

    protected override bool ChangeOperator(CompareOp op)
    {
        var exists = op is CompareOp.Exists or CompareOp.NotExists;
        var place = _filters.IndexOf(Model);
        if (place < 0 || (Comparison == null && !exists)) return false;

        Condition next;
        if (op.NeedsSubquery())
            next = new SubqueryCondition
            {
                Column = exists ? null : Comparison!.Left,
                Not = op is CompareOp.NotInSubquery or CompareOp.NotExists,
                Subquery = (Model as SubqueryCondition)?.Subquery ?? _newSubquery()
            };
        else
        {
            Comparison!.Op = op;
            next = Comparison;
        }
        next.Connector = Model.Connector;
        _filters[place] = Model = next;
        Raise(nameof(SubqueryVisibility));
        Raise(nameof(ColumnVisibility));
        return true;
    }

    protected override void PickColumn(ColumnRef column)
    {
        base.PickColumn(column);
        if (Model is SubqueryCondition { Column: not null } filter) filter.Column = column;
    }

    public Visibility SubqueryVisibility => Model is SubqueryCondition ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>EXISTS does not compare a column.</summary>
    public Visibility ColumnVisibility => Model is SubqueryCondition { Column: null } ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>A HAVING filter: an aggregate of a column (or the grouped column) compared with a value.</summary>
public sealed class HavingRow : ColumnConditionRow
{
    private readonly ColumnCondition _model;

    public HavingRow(ColumnCondition model, IReadOnlyList<BuilderTable> tables, Action changed) : base(model, model, tables, changed) =>
        _model = model;

    public IReadOnlyList<OperatorChoice> Operators => global::LeanSQL.Builder.Operators.ForValues;
    public IReadOnlyList<AggregateChoice> Aggregates => global::LeanSQL.Builder.Operators.ForHaving;

    public Aggregate Agg
    {
        get => _model.Agg;
        set { if (_model.Agg != value) { _model.Agg = value; Changed(); } }
    }
}

/// <summary>A condition of a WHEN part of a CASE column: a column of the block compared with a value.</summary>
public sealed class CaseConditionRow : ColumnConditionRow
{
    public CaseConditionRow(ColumnCondition model, CaseLeg leg, IReadOnlyList<BuilderTable> tables, Action changed)
        : base(model, model, tables, changed) => Leg = leg;

    public CaseLeg Leg { get; }
    public IReadOnlyList<OperatorChoice> Operators => global::LeanSQL.Builder.Operators.ForValues;
}

/// <summary>A WHEN part in the CASE dialog: its conditions and its THEN value.</summary>
public sealed class CaseLegRow : INotifyPropertyChanged
{
    private readonly Action _changed;

    public CaseLegRow(CaseLeg model, int index, IReadOnlyList<BuilderTable> tables, Action changed)
    {
        Model = model;
        _changed = changed;
        Title = $"WHEN  ·  leg {index + 1}";
        Conditions = model.When.Select((c, i) => new CaseConditionRow(c, model, tables, changed) { IsFirst = i == 0 }).ToList();
    }

    public CaseLeg Model { get; }
    public string Title { get; }
    public IReadOnlyList<CaseConditionRow> Conditions { get; }

    public string Then
    {
        get => Model.Then;
        set { Model.Then = value ?? ""; _changed(); }
    }

    // Without this event, WPF keeps the row in memory after its window closes.
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
}

/// <summary>A condition in the join dialog: column to column, or column to value.</summary>
public sealed class JoinConditionRow : ComparisonRow
{
    private readonly ColumnCondition _model;

    public JoinConditionRow(ColumnCondition model, IReadOnlyList<ColumnRef> columns, Action changed) : base(model, model, changed)
    {
        _model = model;
        Columns = columns;
    }

    public IReadOnlyList<ColumnRef> Columns { get; }

    public IReadOnlyList<OperatorChoice> Operators =>
        _model.ComparesColumns ? global::LeanSQL.Builder.Operators.ForColumns : global::LeanSQL.Builder.Operators.ForValues;

    public ColumnRef Left
    {
        get => _model.Left;
        set { if (value != null) { _model.Left = value; Changed(); } }
    }

    public ColumnRef? RightColumn
    {
        get => _model.RightColumn;
        set { if (value != null) { _model.RightColumn = value; Changed(); } }
    }

    public Visibility ColumnVisibility => _model.ComparesColumns ? Visibility.Visible : Visibility.Collapsed;

    public override Visibility ValueVisibility => _model.ComparesColumns ? Visibility.Collapsed : base.ValueVisibility;

    // COLLATE for a column comparison: "+ COLLATE" shows the box, and ✕ clears it.
    private bool _collationShown;

    public IReadOnlyList<string> Collations => global::LeanSQL.Builder.Formatting.Collations;

    public string Collation
    {
        get => _model.Collation;
        set { _model.Collation = value ?? ""; Changed(); }
    }

    public Visibility CollationVisibility =>
        _model.ComparesColumns && (_collationShown || _model.Collation.Length > 0) ? Visibility.Visible : Visibility.Collapsed;

    public Visibility AddCollationVisibility =>
        _model.ComparesColumns && CollationVisibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    public void ShowCollation(bool shown)
    {
        _collationShown = shown;
        Collation = shown ? Collations[0] : "";
        Raise(nameof(CollationVisibility));
        Raise(nameof(AddCollationVisibility));
    }
}
