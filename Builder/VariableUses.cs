namespace LeanSQL.Builder;

/// <summary>
/// The locations where a query uses a variable. The search and the rename read the same list of locations. Thus, a variable that
/// the app shows as not used is also not in the SQL. Pure.
/// </summary>
public static class VariableUses
{
    private enum Kind { Value, List, Sql }

    /// <summary>A text of the query that can contain a variable.</summary>
    /// <param name="Place">The location, in words for the user.</param>
    /// <param name="IsWritten">False if the SQL does not contain the text now, for example TOP when it is off.</param>
    private sealed record Slot(string Place, Kind Kind, string Text, Action<string> Write, bool IsWritten = true);

    /// <summary>Where the query uses the variable, each location one time.</summary>
    public static IReadOnlyList<string> Of(Query q, string name) =>
        Slots(q).Where(s => s.IsWritten && Uses(s, name)).Select(s => s.Place).Distinct().ToList();

    /// <summary>Gives a variable a new name in all locations. Returns false if no location used it.</summary>
    public static bool Rename(Query q, QueryVariable variable, string name)
    {
        var used = Slots(q).Where(s => Uses(s, variable.Name)).ToList();
        foreach (var slot in used) slot.Write(Renamed(slot, variable.Name, name));
        if (q.Variables.LeftOut.Remove(variable.Name)) q.Variables.LeftOut.Add(name);
        variable.Name = name;
        return used.Count > 0;
    }

    /// <summary>What is wrong with the setup SQL, in words for the user. Null if there is nothing wrong.</summary>
    public static string? SetupProblem(Query q)
    {
        var problems = q.Variables.RemovedNames.Select(name => (Name: name, Places: Of(q, name))).Where(r => r.Places.Count > 0)
            .Select(r => $"{r.Name} is still used ({string.Join(", ", r.Places)}), but it isn't declared any more.")
            .Concat(q.Variables.SetupNames.Where(q.Variables.LeftOut.Contains)
                .Select(name => $"Your script gives {name} its value in a part that was left out. Check the value.")).ToList();
        return problems.Count == 0 ? null : string.Join("\n", problems);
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
        var type = comparisons.Where(c => SlotsOf(c, "").Any(s => s.IsWritten && Uses(s, name)))
            .Select(c => c.Agg is Aggregate.Count or Aggregate.CountDistinct ? "int" : c.Left.Table.Column(c.Left.Column)?.Type)
            .FirstOrDefault(t => !string.IsNullOrEmpty(t) && t != "expression"); // the placeholder of a calculated column
        return type ?? (blocks.Any(b => b.UseTop && VariableText.Uses(b.TopValue, name)) ? "int" : "nvarchar(100)");
    }

    private static bool Uses(Slot slot, string name) => slot.Kind switch
    {
        Kind.Sql => VariableText.Uses(slot.Text, name),
        Kind.List => TypedValue.SplitList(slot.Text).Any(part => VariableText.ValueUses(part, name)),
        _ => VariableText.ValueUses(slot.Text, name)
    };

    private static string Renamed(Slot slot, string from, string to) => slot.Kind switch
    {
        Kind.Sql => VariableText.Rename(slot.Text, from, to),
        Kind.List => string.Join(", ", TypedValue.SplitList(slot.Text).Select(part => VariableText.RenameInValue(part, from, to))),
        _ => VariableText.RenameInValue(slot.Text, from, to)
    };

    private static IEnumerable<Slot> Slots(Query q)
    {
        foreach (var v in q.Variables.Items)
            yield return new Slot($"the value of {v.Name}", v.HoldsSql ? Kind.Sql : Kind.Value, v.Value, t => v.Value = t);

        foreach (var block in q.AllBlocks())
            foreach (var slot in SlotsOf(block, q.Label(block)))
                yield return slot;

        foreach (var sort in q.OrderBy.Where(s => s.Raw != null))
            yield return new Slot("ORDER BY", Kind.Sql, sort.Raw!, t => sort.Raw = t);
        yield return new Slot("the text after ORDER BY", Kind.Sql, q.Suffix, t => q.Suffix = t);
    }

    private static IEnumerable<Slot> SlotsOf(QueryBlock block, string label)
    {
        if (block.RawSql is { } raw) yield return new Slot($"the SQL of {label}", Kind.Sql, raw, t => block.RawSql = t);
        yield return new Slot($"TOP in {label}", Kind.Sql, block.TopValue, t => block.TopValue = t, block.UseTop);

        foreach (var output in block.Outputs)
            foreach (var slot in SlotsOf(output, $"a column of {label}"))
                yield return slot;

        foreach (var table in block.Tables.Where(t => t.Call != null))
            for (var i = 0; i < table.Call!.Parts.Count; i++)
            {
                var part = i;
                if (table.Call.Parts[part] is { Column: null, Sql: var text })
                    yield return new Slot($"the APPLY {table.Alias} in {label}", Kind.Sql, text, t => table.RewriteCall(part, t));
            }

        var conditions = block.Filters.Select(c => (c, $"WHERE of {label}"))
            .Concat(block.GroupFilters.Select(c => (c, $"HAVING of {label}")))
            .Concat(block.Joins.SelectMany(j => j.Conditions.Select(c => (c, $"the join of {j.First.Alias} and {j.Second.Alias} in {label}"))));
        foreach (var (condition, place) in conditions)
            foreach (var slot in SlotsOf(condition, place))
                yield return slot;
    }

    private static IEnumerable<Slot> SlotsOf(OutputColumn output, string place)
    {
        if (output.IsCalculated) yield return new Slot(place, Kind.Sql, output.Expression, t => output.Expression = t);
        if (output.Case is { } choice)
        {
            yield return new Slot(place, Kind.Value, choice.Else, t => choice.Else = t);
            foreach (var leg in choice.Legs)
            {
                yield return new Slot(place, Kind.Value, leg.Then, t => leg.Then = t);
                foreach (var slot in leg.When.SelectMany(c => SlotsOf(c, place))) yield return slot;
            }
        }
        foreach (var step in output.Steps)
            yield return new Slot(place, Kind.List, step.Fallbacks, t => step.Fallbacks = t, step.Kind == FormatKind.Coalesce);
    }

    private static IEnumerable<Slot> SlotsOf(Condition condition, string place)
    {
        if (condition is SqlCondition sql) yield return new Slot(place, Kind.Sql, sql.Sql, t => sql.Sql = t);
        if (condition is not ColumnCondition c) yield break;

        // A value that the operator does not use now stays in the row. It must follow a rename, because the user can go back to it.
        var hasValue = c.RightColumn == null && c.Op is not (CompareOp.IsNull or CompareOp.IsNotNull);
        yield return new Slot(place, c.Op is CompareOp.In or CompareOp.NotIn ? Kind.List : Kind.Value, c.Value, t => c.Value = t, hasValue);
        yield return new Slot(place, Kind.Value, c.Value2, t => c.Value2 = t, c.Op == CompareOp.Between);
    }
}
