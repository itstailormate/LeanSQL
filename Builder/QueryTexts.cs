namespace LeanSQL.Builder;

/// <summary>How a box reads its text: a value ("=expr" is SQL), a comma list of such values, or SQL.</summary>
internal enum TextKind { Value, List, Sql }

/// <summary>What a SQL text is in the statement. A parser needs the text around it. <see cref="CallPart"/> is only a part of a call.</summary>
internal enum SqlShape { Expression, Condition, Select, Sort, CallPart, End }

/// <summary>A text of the query that the user can type, and that can contain SQL.</summary>
/// <param name="Place">The location, in words for the user.</param>
/// <param name="Block">The block that contains the text. Null for a variable, because it comes before the query.</param>
/// <param name="IsWritten">False if the SQL does not contain the text now, for example TOP when it is off.</param>
internal sealed record QueryText(string Place, TextKind Kind, SqlShape Shape, QueryBlock? Block, string Text, Action<string> Write,
    bool IsWritten = true);

/// <summary>
/// All typed texts of a query, but not the statements of the setup SQL. The variables and the names of tables use the same list. Thus,
/// none of them can forget a location. Pure.
/// </summary>
internal static class QueryTexts
{
    public static IEnumerable<QueryText> Of(Query q)
    {
        foreach (var v in q.Variables.Items)
            yield return new QueryText($"the value of {v.Name}", v.HoldsSql ? TextKind.Sql : TextKind.Value, SqlShape.Expression, null, v.Value,
                t => v.Value = t);

        foreach (var block in q.AllBlocks())
            foreach (var text in Of(block, q.Label(block)))
                yield return text;

        foreach (var sort in q.OrderBy.Where(s => s.Raw != null))
            yield return new QueryText("ORDER BY", TextKind.Sql, SqlShape.Sort, q.Parts[0], sort.Raw!, t => sort.Raw = t);
        yield return new QueryText("the text after ORDER BY", TextKind.Sql, SqlShape.End, q.Parts[0], q.Suffix, t => q.Suffix = t);
    }

    private static IEnumerable<QueryText> Of(QueryBlock block, string label)
    {
        if (block.RawSql is { } raw)
            yield return new QueryText($"the SQL of {label}", TextKind.Sql, SqlShape.Select, block, raw, t => block.RawSql = t);
        yield return new QueryText($"TOP in {label}", TextKind.Sql, SqlShape.Expression, block, block.TopValue, t => block.TopValue = t,
            block.UseTop);

        foreach (var output in block.Outputs)
            foreach (var text in Of(output, block, $"a column of {label}"))
                yield return text;

        foreach (var table in block.Tables.Where(t => t.Call != null))
            for (var i = 0; i < table.Call!.Parts.Count; i++)
            {
                var part = i;
                if (table.Call.Parts[part] is { Column: null, Sql: var sql })
                    yield return new QueryText($"the APPLY {table.Alias} in {label}", TextKind.Sql, SqlShape.CallPart, block, sql,
                        t => table.RewriteCall(part, t));
            }

        var conditions = block.Filters.Select(c => (c, $"WHERE of {label}"))
            .Concat(block.GroupFilters.Select(c => (c, $"HAVING of {label}")))
            .Concat(block.Joins.SelectMany(j => j.Conditions.Select(c => (c, $"the join of {j.First.Alias} and {j.Second.Alias} in {label}"))));
        foreach (var (condition, place) in conditions)
            foreach (var text in Of(condition, block, place))
                yield return text;
    }

    private static IEnumerable<QueryText> Of(OutputColumn output, QueryBlock block, string place)
    {
        if (output.IsCalculated)
            yield return new QueryText(place, TextKind.Sql, SqlShape.Expression, block, output.Expression, t => output.Expression = t);
        if (output.Case is { } choice)
        {
            yield return new QueryText(place, TextKind.Value, SqlShape.Expression, block, choice.Else, t => choice.Else = t);
            foreach (var leg in choice.Legs)
            {
                yield return new QueryText(place, TextKind.Value, SqlShape.Expression, block, leg.Then, t => leg.Then = t);
                foreach (var text in leg.When.SelectMany(c => Of(c, block, place))) yield return text;
            }
        }
        foreach (var step in output.Steps)
            yield return new QueryText(place, TextKind.List, SqlShape.Expression, block, step.Fallbacks, t => step.Fallbacks = t,
                step.Kind == FormatKind.Coalesce);
    }

    public static IEnumerable<QueryText> Of(Condition condition, QueryBlock? block, string place)
    {
        if (condition is SqlCondition sql) yield return new QueryText(place, TextKind.Sql, SqlShape.Condition, block, sql.Sql, t => sql.Sql = t);
        if (condition is not ColumnCondition c) yield break;

        // A value that the operator does not use now stays in the row. It must follow a rename, because the user can go back to it.
        var hasValue = c.RightColumn == null && c.Op is not (CompareOp.IsNull or CompareOp.IsNotNull);
        var kind = c.Op is CompareOp.In or CompareOp.NotIn ? TextKind.List : TextKind.Value;
        yield return new QueryText(place, kind, SqlShape.Expression, block, c.Value, t => c.Value = t, hasValue);
        yield return new QueryText(place, TextKind.Value, SqlShape.Expression, block, c.Value2, t => c.Value2 = t, c.Op == CompareOp.Between);
    }
}
