using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using LeanSQL.Builder;

namespace LeanSQL.Views.Builder;

/// <summary>A value and its text in a dropdown.</summary>
public sealed record Choice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>An output column in the Formatting view: its steps and the expression that they make.</summary>
public sealed class FormatColumnRow : INotifyPropertyChanged
{
    private readonly Query _query;

    public FormatColumnRow(Query query, OutputColumn model, string name, ObservableCollection<string> collations, Action sqlChanged)
    {
        _query = query;
        Model = model;
        Name = name;
        Steps = model.Steps.Select(s => new FormatStepRow(s, collations, () => { sqlChanged(); Raise(nameof(Preview)); })).ToList();
    }

    public OutputColumn Model { get; }
    public string Name { get; }
    public IReadOnlyList<FormatStepRow> Steps { get; }

    /// <summary>"o.Created · then SUM": the start value of the steps, and the aggregate after them.</summary>
    public string Source
    {
        get
        {
            var from = Model.Ref?.ToString() ?? (Model.Case != null ? "CASE column" : "calculated column");
            return Model.Agg == Aggregate.None ? from : $"{from} · then {Operators.AggregateText(Model.Agg)}";
        }
    }

    public string Preview => SqlGenerator.OutputExpression(_query, Model);
    public Visibility PreviewVisibility => Steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One formatting step, with the editors that its type needs.</summary>
public sealed class FormatStepRow : INotifyPropertyChanged
{
    private readonly Action _changed;

    public FormatStepRow(FormatStep model, ObservableCollection<string> collations, Action changed)
    {
        Model = model;
        Collations = collations;
        _changed = changed;
    }

    public FormatStep Model { get; }

    private static readonly IReadOnlyList<Choice<string>> StyleChoices = Formatting.Styles.Select(s => new Choice<string>(s.Value, s.Text)).ToList();
    private static readonly IReadOnlyList<Choice<TimeUnit>> UnitChoices = Formatting.Units.Select(u => new Choice<TimeUnit>(u.Unit, u.Text)).ToList();

    // Instance properties, because bindings do not see static properties.
    public IReadOnlyList<string> Types => Formatting.Types;
    public IReadOnlyList<Choice<string>> Styles => StyleChoices;
    public IReadOnlyList<Choice<TimeUnit>> Units => UnitChoices;
    public ObservableCollection<string> Collations { get; }

    public string Title => Model.Kind switch
    {
        FormatKind.Convert => "CONVERT",
        FormatKind.TryConvert => "TRY_CONVERT",
        FormatKind.Cast => "CAST",
        FormatKind.TryCast => "TRY_CAST",
        FormatKind.Coalesce => "COALESCE",
        FormatKind.Collate => "COLLATE",
        _ => "TIME"
    };

    public string Hint => Model.Kind switch
    {
        FormatKind.TryConvert or FormatKind.TryCast => "NULL where the value can't be converted",
        FormatKind.Coalesce => "first value that isn't NULL",
        FormatKind.Time => "weeks are ISO: Monday to Sunday",
        _ => ""
    };

    private bool Is(params FormatKind[] kinds) => kinds.Contains(Model.Kind);
    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TypeVisibility => Show(Is(FormatKind.Convert, FormatKind.TryConvert, FormatKind.Cast, FormatKind.TryCast));
    public Visibility StyleVisibility => Show(Is(FormatKind.Convert, FormatKind.TryConvert));
    public Visibility FallbacksVisibility => Show(Is(FormatKind.Coalesce));
    public Visibility UnitVisibility => Show(Is(FormatKind.Time));
    public Visibility CollationVisibility => Show(Is(FormatKind.Collate));

    public string Type
    {
        get => Model.Type;
        set { Model.Type = value ?? ""; _changed(); }
    }

    public string Style
    {
        get => Model.Style;
        set { Model.Style = value ?? ""; _changed(); }
    }

    public string Fallbacks
    {
        get => Model.Fallbacks;
        set { Model.Fallbacks = value ?? ""; _changed(); }
    }

    public TimeUnit Unit
    {
        get => Model.Unit;
        set { Model.Unit = value; _changed(); }
    }

    public string Collation
    {
        get => Model.Collation;
        set { Model.Collation = value ?? ""; _changed(); }
    }

    // Without this event, WPF keeps the row in memory after its window closes.
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
}
