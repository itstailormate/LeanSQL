using LeanSQL.Builder;
using LeanSQL.Builder.Merge;

namespace LeanSQL.Views.Builder;

/// <summary>A query in the list: an open Visual Query, or a new one. <paramref name="Tab"/> is null for a new one.</summary>
public sealed record ListedQuery(string Title, Query Query, QueryBuilderTab? Tab)
{
    public static ListedQuery Of(QueryBuilderTab tab) => new(tab.Title, tab.Query, tab);

    public static ListedQuery New() => new("the new query", new Query(), null);

    /// <summary>The title, the first tables and the database, for example "Visual Query 1 · Customers, Payments · SalesDb".</summary>
    public override string ToString()
    {
        const int shown = 3;
        if (Tab == null) return "A new Visual Query";
        var tables = Query.Parts[0].Tables.Select(t => t.Name).ToList();
        if (tables.Count == 0) return Title;
        return $"{Title} · {string.Join(", ", tables.Take(shown))}{(tables.Count > shown ? ", …" : "")} · {Tab.Database}";
    }
}

/// <summary>A block of the target query.</summary>
public sealed record TargetBlock(QueryBlock Block, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A condition of the join: a column of the added query and a column of the target. An empty side is not in the join.</summary>
public sealed class PairRow(IReadOnlyList<string> columns, IReadOnlyList<ColumnRef> targets, Action changed) : ChoiceRow(changed)
{
    private string? _column;
    private ColumnRef? _target;

    public IReadOnlyList<string> Columns => columns;
    public IReadOnlyList<ColumnRef> Targets => targets;

    /// <summary>The list sets null when its row goes away. That is not a selection of the user.</summary>
    public string? Column
    {
        get => _column;
        set
        {
            if (value == null || value == _column) return;
            _column = value;
            Changed();
        }
    }

    public ColumnRef? Target
    {
        get => _target;
        set
        {
            if (value == null || value == _target) return;
            _target = value;
            Changed();
        }
    }

    public JoinPair? Pair => _column != null && _target != null ? new JoinPair(_column, _target) : null;

    public static PairRow Of(JoinPair pair, IReadOnlyList<string> columns, IReadOnlyList<ColumnRef> targets, Action changed) =>
        new(columns, targets, changed) { _column = pair.Column, _target = pair.Target };
}

/// <summary>A column of the added query, with its checkbox.</summary>
public sealed class ShowRow(string name, string type, Action changed) : ChoiceRow(changed)
{
    private bool _show;

    public string Name => name;
    public string Type => type;

    public bool Show
    {
        get => _show;
        set
        {
            if (_show == value) return;
            _show = value;
            Changed();
        }
    }
}
