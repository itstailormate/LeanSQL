using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

internal sealed partial class QueryImporter
{
    // ───────────────────────────── FROM and joins ─────────────────────────────

    private void ImportSources(Scope scope, QuerySpecification spec)
    {
        var joins = new List<(JoinKind Kind, BuilderTable Table, BooleanExpression On)>();
        var leafCount = spec.FromClause.TableReferences.Sum(CountLeaves);

        void Walk(TableReference reference)
        {
            switch (reference)
            {
                case QualifiedJoin join:
                    if (join.JoinHint != JoinHint.None) throw new KeepWhole("a join has a LOOP / HASH / MERGE hint");
                    Walk(join.FirstTableReference);
                    var joined = Leaf(scope, spec, join.SecondTableReference, leafCount);
                    joins.Add((join.QualifiedJoinType switch
                    {
                        QualifiedJoinType.LeftOuter => JoinKind.Left,
                        QualifiedJoinType.RightOuter => JoinKind.Right,
                        QualifiedJoinType.FullOuter => JoinKind.Full,
                        _ => JoinKind.Inner
                    }, joined, join.SearchCondition));
                    break;
                case UnqualifiedJoin cross when cross.UnqualifiedJoinType == UnqualifiedJoinType.CrossJoin:
                    Walk(cross.FirstTableReference);
                    Leaf(scope, spec, cross.SecondTableReference, leafCount); // sources without a join become CROSS JOINs
                    break;
                case UnqualifiedJoin apply:
                    Walk(apply.FirstTableReference);
                    Leaf(scope, spec, apply.SecondTableReference, leafCount,
                        apply.UnqualifiedJoinType == UnqualifiedJoinType.OuterApply ? ApplyKind.Outer : ApplyKind.Cross);
                    break;
                default:
                    Leaf(scope, spec, reference, leafCount);
                    break;
            }
        }
        // "A, B RIGHT JOIN C" joins B and C first. The builder writes one chain (A CROSS JOIN B RIGHT JOIN C), which gives different rows.
        if (spec.FromClause.TableReferences.Skip(1).Any(HasRightOrFullJoin))
            throw new KeepWhole("a RIGHT or FULL JOIN comes after a comma in its FROM clause");
        foreach (var reference in spec.FromClause.TableReferences) Walk(reference);

        // Attach each join to the earlier source that its ON clause compares with (or to the first source, if there is no such source).
        var block = scope.Block;
        foreach (var (kind, table, on) in joins)
        {
            var conditions = Conditions(scope, on, subqueries: false, having: false);
            // Only ON conditions go in the summary. A SQL condition in WHERE or HAVING has its own row in the panel.
            foreach (var kept in conditions.OfType<SqlCondition>())
                _notes.Add($"{_query.Label(scope.Block)} ON of {table.Alias}: kept as written: {kept.Sql}");
            var earlier = block.Tables.Take(block.Tables.IndexOf(table)).ToList();
            var first = conditions.OfType<ColumnCondition>()
                .Where(c => c.ComparesColumns)
                .Select(c => c.Left.Table == table ? c.RightColumn!.Table : c.RightColumn!.Table == table ? c.Left.Table : null)
                .FirstOrDefault(t => t != null && earlier.Contains(t)) ?? earlier[0];
            block.Joins.Add(new Join { First = first, Second = table, Kind = kind, Conditions = conditions });
        }
    }

    private static bool HasRightOrFullJoin(TableReference reference) =>
        reference is QualifiedJoin { QualifiedJoinType: QualifiedJoinType.RightOuter or QualifiedJoinType.FullOuter } ||
        (reference is JoinTableReference join && (HasRightOrFullJoin(join.FirstTableReference) || HasRightOrFullJoin(join.SecondTableReference)));

    private static int CountLeaves(TableReference reference) => reference switch
    {
        JoinTableReference join => CountLeaves(join.FirstTableReference) + CountLeaves(join.SecondTableReference),
        _ => 1
    };

    /// <summary>Adds one source to the block and to the scope.</summary>
    private BuilderTable Leaf(Scope scope, QuerySpecification spec, TableReference reference, int leafCount, ApplyKind apply = ApplyKind.None)
    {
        var (table, alias) = reference switch
        {
            NamedTableReference when apply != ApplyKind.None => throw new KeepWhole("it uses APPLY with a table"),
            NamedTableReference named => TableLeaf(scope.Block, spec, named, onlySource: leafCount == 1),
            QueryDerivedTable derived => SubselectLeaf(scope.Block, derived, apply),
            JoinParenthesisTableReference => throw new KeepWhole("it groups joins in brackets"),
            _ when apply != ApplyKind.None => CallLeaf(scope, spec, reference, apply),
            _ => throw new KeepWhole("it reads from a table function, OPENJSON, VALUES or a table variable")
        };
        if (!string.Equals(table.Alias, alias, StringComparison.Ordinal)) scope.Block.RenameAlias(table, alias);
        scope.Add(alias, table);
        return table;
    }

    /// <summary>The position of the next box, until the layout sets it.</summary>
    private static (double X, double Y) NextSpot(QueryBlock block)
    {
        var n = block.Tables.Count;
        return (40 + n % 4 * 330.0, 40 + n / 4 * 360.0);
    }

    /// <summary>A table, a view or a CTE.</summary>
    private (BuilderTable Table, string Alias) TableLeaf(QueryBlock block, QuerySpecification spec, NamedTableReference named, bool onlySource)
    {
        if (named.TemporalClause != null || named.TableSampleClause != null)
            throw new KeepWhole("a table uses FOR SYSTEM_TIME or TABLESAMPLE");
        var o = named.SchemaObject;
        if (o.ServerIdentifier != null) throw new KeepWhole("it reads from a linked server");
        var name = o.BaseIdentifier.Value;
        var alias = named.Alias?.Value ?? name;
        var (x, y) = NextSpot(block);

        if (o.SchemaIdentifier == null && o.DatabaseIdentifier == null && _ctes.TryGetValue(name, out var cte))
            return (block.AddSource(cte, x, y), alias);

        var database = o.DatabaseIdentifier?.Value ?? _database;
        var schema = o.SchemaIdentifier?.Value ?? "";
        var columns = CatalogColumns(database, schema.Length > 0 ? schema : "dbo", name);
        if (columns == null && !name.StartsWith('#')) NoteUnreadable(alias, name);
        var table = block.AddTable(database, schema, name, columns ?? ColumnsNamed(spec, alias, name, onlySource), x, y);
        table.Hints = string.Join(", ", named.TableHints.Select(Text));
        return (table, alias);
    }

    private (BuilderTable Table, string Alias) SubselectLeaf(QueryBlock block, QueryDerivedTable derived, ApplyKind apply)
    {
        if (derived.Columns.Count > 0) throw new KeepWhole("a subselect lists its column names after its alias");
        var alias = derived.Alias.Value;
        var (x, y) = NextSpot(block);
        var sub = _query.NewSubquery(block);
        _query.Rename(sub, alias);
        var table = block.AddSource(sub, x, y);
        table.Apply = apply; // before Fill, which looks at it
        if (derived.QueryExpression is QuerySpecification inner) Fill(sub, inner, statementLevel: false);
        else Keep(sub, derived.QueryExpression, "it combines several SELECTs (UNION / EXCEPT / INTERSECT)");
        return (table, alias);
    }

    /// <summary>A function call with APPLY. At this time, the scope has only the sources before the call.</summary>
    private (BuilderTable Table, string Alias) CallLeaf(Scope scope, QuerySpecification spec, TableReference reference, ApplyKind apply)
    {
        var read = CallReader.Read(reference, _sql, scope, out var reason) ?? throw new KeepWhole(reason);
        var alias = ((TableReferenceWithAlias)reference).Alias.Value;
        var columns = read.Columns != null ? SourceColumns.All(read.Columns)
            : read.Function is { } f ? CatalogColumns(f.Database ?? _database, f.Schema, f.Name)
            : null;
        if (columns == null) NoteUnreadable(alias, read.Call.Name);
        var (x, y) = NextSpot(scope.Block);
        return (scope.Block.AddApply(apply, read.Call, columns ?? ColumnsNamed(spec, alias, alias, onlySource: false), x, y), alias);
    }

    /// <summary>The columns of a table or a table function. Null if the app could not read them.</summary>
    private SourceColumns? CatalogColumns(string database, string schema, string name) =>
        _catalog.GetValueOrDefault(SqlImport.Key(database, schema, name)) is { } columns ? SourceColumns.All(columns) : null;

    private void NoteUnreadable(string alias, string name) =>
        _notes.Add($"{alias}: couldn't read the columns of {name}; showing the ones the query uses.");

    /// <summary>
    /// Use this if the app cannot read the columns of a table (a #temp table, or no permission). It gives the columns
    /// that the query names.
    /// </summary>
    private static SourceColumns ColumnsNamed(QuerySpecification spec, string alias, string name, bool onlySource)
    {
        var finder = new ColumnUses();
        spec.Accept(finder);
        return SourceColumns.Some(finder.Found
            .Where(c => c.ColumnType == ColumnType.Regular && c.MultiPartIdentifier != null)
            .Select(c => c.MultiPartIdentifier.Identifiers)
            .Where(ids => ids.Count >= 2
                ? ids[^2].Value.IsSameName(alias) || ids[^2].Value.IsSameName(name)
                : onlySource)
            .Select(ids => ids[^1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(column => new BuilderColumn { Name = column, Type = "" })
            .ToList());
    }

    // ───────────────────────────── SELECT list ─────────────────────────────

    /// <summary>Adds the output columns. Returns the GROUP BY columns for the columns without an aggregate.</summary>
    private HashSet<string> ImportOutputs(Scope scope, IList<SelectElement> elements)
    {
        var block = scope.Block;
        var keys = new HashSet<string>();
        foreach (var element in elements)
        {
            switch (element)
            {
                case SelectStarExpression { Qualifier: null } when elements.Count == 1:
                    break; // SELECT *: no output columns

                case SelectStarExpression star:
                    var sources = star.Qualifier == null
                        ? block.Tables.ToList()
                        : new List<BuilderTable> { scope.Table(star.Qualifier.Identifiers[^1].Value) ?? throw new KeepWhole("it selects * from an unknown source") };
                    foreach (var source in sources)
                    {
                        if (!source.HasAllColumns)
                            throw new KeepWhole($"it selects {source.Alias}.* and the columns of {source.Alias} couldn't be read");
                        foreach (var column in source.Columns)
                        {
                            var reference = new ColumnRef(source, column.Name);
                            block.Outputs.Add(new OutputColumn { Ref = reference });
                            keys.Add(ColumnKey(reference));
                        }
                    }
                    break;

                case SelectScalarExpression scalar:
                    var (output, key) = Output(scope, scalar.Expression);
                    output.Alias = scalar.ColumnName?.Value ?? NameOf(output, scalar.Expression);
                    block.Outputs.Add(output);
                    if (key != null) _outputKeys[output] = key;
                    if (output.Agg == Aggregate.None && key != null && !SqlGenerator.IsConstant(output)) keys.Add(key);
                    break;

                default:
                    throw new ImportException("SELECT @variable = … assigns variables; Visual Query only builds queries that return rows.");
            }
        }
        return keys;
    }

    /// <summary>
    /// The name of a column that the app could not attach to a source: a column of the outer query (o.Total → Total), or a column
    /// without an alias of a source that the app cannot read. The builder shows it as a calculated column. Without this name, it
    /// gets a different one, and then other blocks cannot find it.
    /// </summary>
    private static string? NameOf(OutputColumn output, ScalarExpression e) =>
        output.IsCalculated && e is ColumnReferenceExpression { ColumnType: ColumnType.Regular } column
            ? column.MultiPartIdentifier.Identifiers[^1].Value
            : null;

    /// <summary>
    /// One SELECT item: a column, an aggregate, a CASE column, or a calculated column as written.
    /// Formatting wrappers (CONVERT, COALESCE, YEAR, …) around these items become steps.
    /// </summary>
    private (OutputColumn Output, string? Key) Output(Scope scope, ScalarExpression e)
    {
        if (scope.Column(e) is { } column) return (new OutputColumn { Ref = column }, ColumnKey(column));

        if (e is FunctionCall call && AggregateOf(call) is { } agg && call.Parameters.Count == 1)
        {
            var argument = call.Parameters[0];
            if (scope.Column(argument) is { } counted) return (new OutputColumn { Ref = counted, Agg = agg }, null);
            if (Unwrap(argument) is ({ Count: > 0 } inside, var core) && scope.Column(core, ignoreCollation: true) is { } formatted)
            {
                var output = new OutputColumn { Ref = formatted, Agg = agg };
                output.Steps.AddRange(inside); // SUM(COALESCE(x, 0)): the formatting comes before the aggregate. The builder writes it the same way.
                return (output, null);
            }
            if (argument is ColumnReferenceExpression { ColumnType: ColumnType.Wildcard })
                return (new OutputColumn { Expression = "*", Agg = agg }, null); // COUNT(*)
            return (new OutputColumn { Expression = Text(argument), Agg = agg }, null);
        }

        // CONVERT(…, x), COALESCE(x, …), YEAR(x) …: get the value in the wrappers, and make the wrappers into steps.
        // Do this only around a value without an aggregate. The builder formats the value before the aggregate.
        if (Unwrap(e) is ({ Count: > 0 } steps, var inner))
        {
            OutputColumn? value =
                scope.Column(inner, ignoreCollation: true) is { } formattedColumn ? new OutputColumn { Ref = formattedColumn }
                : inner is SearchedCaseExpression or SimpleCaseExpression && Case(scope, inner) is { } formattedCase ? new OutputColumn { Case = formattedCase }
                : null; // around other items (an aggregate, an expression), the full item stays a calculated column
            if (value != null)
            {
                value.Steps.AddRange(steps);
                return (value, SqlKey(e));
            }
        }

        if (e is SearchedCaseExpression or SimpleCaseExpression)
        {
            if (Case(scope, e) is { } kase) return (new OutputColumn { Case = kase }, SqlKey(e));
            _notes.Add($"{_query.Label(scope.Block)}: a CASE column is kept as a calculated column (the CASE editor can't show one of its conditions).");
        }

        return (new OutputColumn { Expression = Text(e) }, SqlKey(e));
    }

    /// <summary>
    /// COUNT / COUNT DISTINCT / SUM / AVG / MIN / MAX as a plain aggregate (no OVER, and no DISTINCT on the other
    /// aggregates).
    /// </summary>
    private static Aggregate? AggregateOf(FunctionCall call)
    {
        if (call.OverClause != null || call.CallTarget != null) return null;
        var distinct = call.UniqueRowFilter == UniqueRowFilter.Distinct;
        return call.FunctionName.Value.ToUpperInvariant() switch
        {
            "COUNT" => distinct ? Aggregate.CountDistinct : Aggregate.Count,
            "SUM" when !distinct => Aggregate.Sum,
            "AVG" when !distinct => Aggregate.Avg,
            "MIN" when !distinct => Aggregate.Min,
            "MAX" when !distinct => Aggregate.Max,
            _ => null
        };
    }

    /// <summary>A CASE that the CASE editor can show. Each WHEN contains only conditions on columns.</summary>
    private CaseExpression? Case(Scope scope, ScalarExpression e)
    {
        var result = new CaseExpression();
        switch (e)
        {
            case SearchedCaseExpression searched:
                foreach (var when in searched.WhenClauses)
                {
                    var conditions = Conditions(scope, when.WhenExpression, subqueries: false, having: false);
                    if (conditions.Any(c => c is not ColumnCondition)) return null;
                    result.Legs.Add(new CaseLeg { When = conditions.Cast<ColumnCondition>().ToList(), Then = ResultText(when.ThenExpression) });
                }
                if (searched.ElseExpression != null) result.Else = ResultText(searched.ElseExpression);
                return result;

            case SimpleCaseExpression simple when scope.Column(simple.InputExpression) is { } input:
                foreach (var when in simple.WhenClauses)
                    result.Legs.Add(new CaseLeg
                    {
                        When = { new ColumnCondition { Left = input, Op = CompareOp.Equal, Value = ValueText(when.WhenExpression, input) } },
                        Then = ResultText(when.ThenExpression)
                    });
                if (simple.ElseExpression != null) result.Else = ResultText(simple.ElseExpression);
                return result;

            default:
                return null;
        }
    }

    /// <summary>
    /// A THEN or ELSE value as the CASE editor types it. Text in quotes and numbers stay as written. All other values
    /// become =SQL, also a text with COLLATE.
    /// </summary>
    private string ResultText(ScalarExpression e) => e switch
    {
        StringLiteral { Collation: null } or IntegerLiteral or NumericLiteral or NullLiteral => Text(e),
        _ when IsVariable(e) => Text(e),
        _ => "=" + Text(e)
    };

    /// <summary>A variable of the query, without COLLATE. In a value box, its name is sufficient.</summary>
    private bool IsVariable(ScalarExpression e) => e is VariableReference { Collation: null } variable && _variables.Contains(variable.Name);

    // ───────────────────────────── conditions ─────────────────────────────

    /// <summary>
    /// A WHERE, HAVING, ON or WHEN condition as a list joined by AND / OR. Without brackets,
    /// the list has the same meaning (AND binds more strongly than OR, with or without brackets). If the list cannot
    /// show a group in brackets, the group stays as written.
    /// </summary>
    private List<Condition> Conditions(Scope scope, BooleanExpression e, bool subqueries, bool having)
    {
        var list = new List<Condition>();
        void Walk(BooleanExpression x, string connector)
        {
            if (x is BooleanBinaryExpression binary)
            {
                Walk(binary.FirstExpression, connector);
                Walk(binary.SecondExpression, binary.BinaryExpressionType == BooleanBinaryExpressionType.Or ? "OR" : "AND");
                return;
            }
            if (x is BooleanParenthesisExpression { Expression: not BooleanBinaryExpression } bracketed)
            {
                Walk(bracketed.Expression, connector);
                return;
            }

            var condition = Predicate(scope, x, subqueries, having) ?? new SqlCondition { Sql = Text(x) };
            condition.Connector = connector;
            list.Add(condition);
        }
        Walk(e, "AND");
        return list;
    }

    /// <summary>Two columns compared, with one COLLATE (or the same COLLATE on the two sides).</summary>
    private static (ColumnRef Left, ColumnRef Right, string Collation)? Collated(Scope scope, BooleanComparisonExpression comparison)
    {
        var first = (comparison.FirstExpression as PrimaryExpression)?.Collation?.Value;
        var second = (comparison.SecondExpression as PrimaryExpression)?.Collation?.Value;
        if ((first ?? second) is not { } collation || (first != null && second != null && first != second)) return null;
        if (scope.Column(comparison.FirstExpression, ignoreCollation: true) is not { } left ||
            scope.Column(comparison.SecondExpression, ignoreCollation: true) is not { } right) return null;
        return (left, right, collation);
    }

    /// <summary>A single condition that the builder can show. Returns null if there is no such condition.</summary>
    private Condition? Predicate(Scope scope, BooleanExpression e, bool subqueries, bool having)
    {
        switch (e)
        {
            case BooleanComparisonExpression comparison:
            {
                CompareOp? op = comparison.ComparisonType switch
                {
                    BooleanComparisonType.Equals => CompareOp.Equal,
                    BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => CompareOp.NotEqual,
                    BooleanComparisonType.LessThan => CompareOp.Less,
                    BooleanComparisonType.LessThanOrEqualTo => CompareOp.LessOrEqual,
                    BooleanComparisonType.GreaterThan => CompareOp.Greater,
                    BooleanComparisonType.GreaterThanOrEqualTo => CompareOp.GreaterOrEqual,
                    _ => null
                };
                if (op == null) return null;

                // a.x = b.y COLLATE c (on one of the two sides): a column comparison with a collation.
                if (!having && Collated(scope, comparison) is { } collated)
                    return new ColumnCondition { Left = collated.Left, RightColumn = collated.Right, Op = op.Value, Collation = collated.Collation };

                if (Operand(scope, comparison.FirstExpression, having) is ({ } left, var agg))
                {
                    var condition = new ColumnCondition { Left = left, Agg = agg, Op = op.Value };
                    if (!having && scope.Column(comparison.SecondExpression) is { } right) condition.RightColumn = right;
                    else condition.Value = ValueText(comparison.SecondExpression, left, numeric: agg is Aggregate.Count or Aggregate.CountDistinct);
                    return condition;
                }
                // value = column: turn the comparison around
                if (!having && scope.Column(comparison.SecondExpression) is { } column)
                    return new ColumnCondition { Left = column, Op = Mirror(op.Value), Value = ValueText(comparison.FirstExpression, column) };
                return null;
            }

            case BooleanIsNullExpression isNull when Operand(scope, isNull.Expression, having) is ({ } left, var agg):
                return new ColumnCondition { Left = left, Agg = agg, Op = isNull.IsNot ? CompareOp.IsNotNull : CompareOp.IsNull };

            case LikePredicate like when like.EscapeExpression == null && scope.Column(like.FirstExpression) is { } left:
                return new ColumnCondition { Left = left, Op = like.NotDefined ? CompareOp.NotLike : CompareOp.Like, Value = ValueText(like.SecondExpression, left) };

            case InPredicate @in when scope.Column(@in.Expression) is { } left:
                if (@in.Subquery != null)
                    return subqueries
                        ? new SubqueryCondition { Column = left, Not = @in.NotDefined, Subquery = Subselect(scope.Block, @in.Subquery.QueryExpression) }
                        : null;
                if (@in.Values.Any(v => v is not Literal && !IsVariable(v))) return null;
                return new ColumnCondition
                {
                    Left = left,
                    Op = @in.NotDefined ? CompareOp.NotIn : CompareOp.In,
                    Value = string.Join(", ", @in.Values.Select(v => ValueText(v, left)))
                };

            case BooleanTernaryExpression { TernaryExpressionType: BooleanTernaryExpressionType.Between } between
                when scope.Column(between.FirstExpression) is { } left:
                return new ColumnCondition
                {
                    Left = left,
                    Op = CompareOp.Between,
                    Value = ValueText(between.SecondExpression, left),
                    Value2 = ValueText(between.ThirdExpression, left)
                };

            case ExistsPredicate exists when subqueries:
                return new SubqueryCondition { Subquery = Subselect(scope.Block, exists.Subquery.QueryExpression) };

            case BooleanNotExpression { Expression: ExistsPredicate exists } when subqueries:
                return new SubqueryCondition { Not = true, Subquery = Subselect(scope.Block, exists.Subquery.QueryExpression) };

            default:
                return null;
        }
    }

    /// <summary>The left side of a condition: a column. In HAVING, it can also be an aggregate of a column.</summary>
    private static (ColumnRef, Aggregate)? Operand(Scope scope, ScalarExpression e, bool having)
    {
        if (scope.Column(e) is { } column) return (column, Aggregate.None);
        if (having && e is FunctionCall call && AggregateOf(call) is { } agg && call.Parameters.Count == 1 &&
            scope.Column(call.Parameters[0]) is { } argument)
            return (argument, agg);
        return null;
    }

    private static CompareOp Mirror(CompareOp op) => op switch
    {
        CompareOp.Less => CompareOp.Greater,
        CompareOp.LessOrEqual => CompareOp.GreaterOrEqual,
        CompareOp.Greater => CompareOp.Less,
        CompareOp.GreaterOrEqual => CompareOp.LessOrEqual,
        _ => op
    };

    /// <summary>
    /// A value as the builder types it, so that the generated SQL is the same as the original SQL. Text
    /// literals keep their quotes. Numbers stay bare if the column is numeric.
    /// All other values (numbers on other columns, functions, expressions, a value with COLLATE) become =SQL.
    /// </summary>
    private string ValueText(ScalarExpression e, ColumnRef column, bool numeric = false)
    {
        if (e is StringLiteral { Collation: null }) return Text(e);
        if (e is NullLiteral) return "NULL";
        if (IsVariable(e)) return Text(e);
        var text = Text(e);
        var numericColumn = numeric || TypedValue.IsNumericType(column.Table.Column(column.Column)?.Type ?? "");
        return e is IntegerLiteral or NumericLiteral && numericColumn ? text : "=" + text;
    }

    private QueryBlock Subselect(QueryBlock parent, QueryExpression e)
    {
        var sub = _query.NewSubquery(parent);
        if (e is QuerySpecification spec) Fill(sub, spec, statementLevel: false);
        else Keep(sub, e, "it combines several SELECTs (UNION / EXCEPT / INTERSECT)");
        return sub;
    }
}
