namespace LeanSQL.Builder;

/// <summary>
/// The locations where a query uses a variable. The search and the rename read the same list of texts (<see cref="QueryTexts"/>). Thus, a
/// variable that the app shows as not used is also not in the SQL. Pure.
/// </summary>
public static class VariableUses
{
    /// <summary>Where the query uses the variable, each location one time.</summary>
    public static IReadOnlyList<string> Of(Query q, string name) =>
        QueryTexts.Of(q).Where(t => t.IsWritten && Uses(t, name)).Select(t => t.Place).Distinct().ToList();

    /// <summary>Gives a variable a new name in all locations. Returns false if no location used it.</summary>
    public static bool Rename(Query q, QueryVariable variable, string name)
    {
        var used = QueryTexts.Of(q).Where(t => Uses(t, variable.Name)).ToList();
        foreach (var text in used) text.Write(Renamed(text, variable.Name, name));
        variable.Name = name;
        return used.Count > 0;
    }

    /// <summary>
    /// The type for a variable that the SQL did not declare: the type of the column that it is compared with, int for TOP, or
    /// nvarchar(100).
    /// </summary>
    internal static string TypeFor(Query q, string name)
    {
        var blocks = q.AllBlocks().ToList();
        var comparisons = blocks.SelectMany(b => b.Filters.Concat(b.GroupFilters).Concat(b.Joins.SelectMany(j => j.Conditions))
            .Concat(b.Outputs.Where(o => o.Case != null).SelectMany(o => o.Case!.Legs).SelectMany(l => l.When))).OfType<ColumnCondition>();
        var type = comparisons.Where(c => QueryTexts.Of(c, null, "").Any(t => t.IsWritten && Uses(t, name)))
            .Select(c => c.Agg is Aggregate.Count or Aggregate.CountDistinct ? "int" : c.Left.Table.Column(c.Left.Column)?.Type)
            .FirstOrDefault(t => !string.IsNullOrEmpty(t) && t != "expression"); // the placeholder of a calculated column
        return type ?? (blocks.Any(b => b.UseTop && VariableText.Uses(b.TopValue, name)) ? "int" : "nvarchar(100)");
    }

    private static bool Uses(QueryText text, string name) => text.Kind switch
    {
        TextKind.Sql => VariableText.Uses(text.Text, name),
        TextKind.List => TypedValue.SplitList(text.Text).Any(part => VariableText.ValueUses(part, name)),
        _ => VariableText.ValueUses(text.Text, name)
    };

    private static string Renamed(QueryText text, string from, string to) => text.Kind switch
    {
        TextKind.Sql => VariableText.Rename(text.Text, from, to),
        TextKind.List => string.Join(", ", TypedValue.SplitList(text.Text).Select(part => VariableText.RenameInValue(part, from, to))),
        _ => VariableText.RenameInValue(text.Text, from, to)
    };
}
