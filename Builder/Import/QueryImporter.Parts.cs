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
                    Leaf(scope, spec, cross.SecondTableReference, leafCount); // unjoined sources are CROSS JOINed
                    break;
                case UnqualifiedJoin:
                    throw new KeepWhole("it uses CROSS APPLY or OUTER APPLY");
                default:
                    Leaf(scope, spec, reference, leafCount);
                    break;
            }
        }
        foreach (var reference in spec.FromClause.TableReferences) Walk(reference);

        // Each join hangs off the earlier source its ON clause compares with (the first one, if none).
        var block = scope.Block;
        foreach (var (kind, table, on) in joins)
        {
            var conditions = Conditions(scope, on, $"ON of {table.Alias}", subqueries: false, having: false);
            var earlier = block.Tables.Take(block.Tables.IndexOf(table)).ToList();
            var first = conditions
                .Where(c => c.Raw == null && c.RightColumn != null)
                .Select(c => c.Left.Table == table ? c.RightColumn!.Table : c.RightColumn!.Table == table ? c.Left.Table : null)
                .FirstOrDefault(t => t != null && earlier.Contains(t)) ?? earlier[0];
            block.Joins.Add(new Join { First = first, Second = table, Kind = kind, Conditions = conditions });
        }
    }

    private static int CountLeaves(TableReference reference) => reference switch
    {
        JoinTableReference join => CountLeaves(join.FirstTableReference) + CountLeaves(join.SecondTableReference),
        _ => 1
    };

    /// <summary>One source: a table or view, a CTE, or a subselect.</summary>
    private BuilderTable Leaf(Scope scope, QuerySpecification spec, TableReference reference, int leafCount)
    {
        var block = scope.Block;
        var n = block.Tables.Count;
        var (x, y) = (40 + n % 4 * 330.0, 40 + n / 4 * 360.0);

        BuilderTable table;
        string alias;
        switch (reference)
        {
            case NamedTableReference named:
            {
                if (named.TemporalClause != null || named.TableSampleClause != null)
                    throw new KeepWhole("a table uses FOR SYSTEM_TIME or TABLESAMPLE");
                var o = named.SchemaObject;
                if (o.ServerIdentifier != null) throw new KeepWhole("it reads from a linked server");
                var name = o.BaseIdentifier.Value;
                alias = named.Alias?.Value ?? name;

                if (o.SchemaIdentifier == null && o.DatabaseIdentifier == null && _ctes.TryGetValue(name, out var cte))
                {
                    table = block.AddSource(cte, x, y);
                    break;
                }

                var database = o.DatabaseIdentifier?.Value ?? _database;
                var schema = o.SchemaIdentifier?.Value ?? "";
                var columns = _catalog.GetValueOrDefault(SqlImport.Key(database, schema.Length > 0 ? schema : "dbo", name));
                if (columns == null)
                {
                    columns = ColumnsNamed(spec, alias, name, onlySource: leafCount == 1);
                    if (!name.StartsWith('#'))
                        _notes.Add($"{alias}: couldn't read the columns of {name}; showing the ones the query uses.");
                }
                table = block.AddTable(database, schema, name, columns, x, y);
                table.Hints = string.Join(", ", named.TableHints.Select(Text));
                break;
            }
            case QueryDerivedTable derived:
            {
                if (derived.Columns.Count > 0) throw new KeepWhole("a subselect lists its column names after its alias");
                alias = derived.Alias.Value;
                var sub = _query.NewSubquery(block);
                _query.Rename(sub, alias);
                table = block.AddSource(sub, x, y);
                if (derived.QueryExpression is QuerySpecification inner) Fill(sub, inner, statementLevel: false);
                else Keep(sub, derived.QueryExpression, "it combines several SELECTs (UNION / EXCEPT / INTERSECT)");
                break;
            }
            case JoinParenthesisTableReference:
                throw new KeepWhole("it groups joins in brackets");
            default:
                throw new KeepWhole("it reads from a table function, OPENJSON, VALUES or a table variable");
        }

        if (!string.Equals(table.Alias, alias, StringComparison.Ordinal)) block.RenameAlias(table, alias);
        scope.Add(alias, table);
        return table;
    }

    /// <summary>When a table's columns can't be read (a #temp table, no permission): the ones the query names.</summary>
    private static IReadOnlyList<BuilderColumn> ColumnsNamed(QuerySpecification spec, string alias, string name, bool onlySource)
    {
        var finder = new ColumnFinder();
        spec.Accept(finder);
        return finder.Found
            .Where(c => c.ColumnType == ColumnType.Regular && c.MultiPartIdentifier != null)
            .Select(c => c.MultiPartIdentifier.Identifiers)
            .Where(ids => ids.Count >= 2
                ? string.Equals(ids[^2].Value, alias, StringComparison.OrdinalIgnoreCase) || string.Equals(ids[^2].Value, name, StringComparison.OrdinalIgnoreCase)
                : onlySource)
            .Select(ids => ids[^1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(column => new BuilderColumn { Name = column, Type = "" })
            .ToList();
    }

    // ───────────────────────────── SELECT list ─────────────────────────────

    /// <summary>Adds the output columns; returns what the non-aggregated ones group by.</summary>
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
                        if (source.Block is { IsRaw: true, RawColumns: null } || !HasCatalogColumns(source))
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
                    output.Alias = scalar.ColumnName?.Value;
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

    /// <summary>A database table whose columns were read from the catalog (not guessed from the query).</summary>
    private bool HasCatalogColumns(BuilderTable table) =>
        table.Kind != SourceKind.Table ||
        _catalog.GetValueOrDefault(SqlImport.Key(table.Database, table.Schema.Length > 0 ? table.Schema : "dbo", table.Name)) != null;

    /// <summary>
    /// One SELECT item: a column, an aggregate, a CASE column, or a calculated column as written.
    /// Formatting wrappers (CONVERT, COALESCE, YEAR, …) around any of these become steps.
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
                output.Steps.AddRange(inside); // SUM(COALESCE(x, 0)): formatting before the aggregate, as the builder writes it
                return (output, null);
            }
            if (argument is ColumnReferenceExpression { ColumnType: ColumnType.Wildcard })
                return (new OutputColumn { Expression = "*", Agg = agg }, null); // COUNT(*)
            return (new OutputColumn { Expression = Text(argument), Agg = agg }, null);
        }

        // CONVERT(…, x), COALESCE(x, …), YEAR(x) …: the value inside, with the wrappers as steps.
        // Only around a non-aggregated value: the builder formats before aggregating.
        if (Unwrap(e) is ({ Count: > 0 } steps, var inner))
        {
            OutputColumn? value =
                scope.Column(inner, ignoreCollation: true) is { } formattedColumn ? new OutputColumn { Ref = formattedColumn }
                : inner is SearchedCaseExpression or SimpleCaseExpression && Case(scope, inner) is { } formattedCase ? new OutputColumn { Case = formattedCase }
                : null; // around anything else (an aggregate, an expression) the whole item stays a calculated column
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

    /// <summary>COUNT / COUNT DISTINCT / SUM / AVG / MIN / MAX as a plain aggregate (no OVER, no DISTINCT on the others).</summary>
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

    /// <summary>A CASE the CASE editor can show: every WHEN made of conditions on columns.</summary>
    private CaseExpression? Case(Scope scope, ScalarExpression e)
    {
        var result = new CaseExpression();
        switch (e)
        {
            case SearchedCaseExpression searched:
                foreach (var when in searched.WhenClauses)
                {
                    var conditions = Conditions(scope, when.WhenExpression, context: null, subqueries: false, having: false);
                    if (conditions.Any(c => c.Raw != null)) return null;
                    result.Legs.Add(new CaseLeg { When = conditions, Then = ResultText(when.ThenExpression) });
                }
                if (searched.ElseExpression != null) result.Else = ResultText(searched.ElseExpression);
                return result;

            case SimpleCaseExpression simple when scope.Column(simple.InputExpression) is { } input:
                foreach (var when in simple.WhenClauses)
                    result.Legs.Add(new CaseLeg
                    {
                        When = { new Condition { Left = input, Op = CompareOp.Equal, Value = ValueText(when.WhenExpression, input) } },
                        Then = ResultText(when.ThenExpression)
                    });
                if (simple.ElseExpression != null) result.Else = ResultText(simple.ElseExpression);
                return result;

            default:
                return null;
        }
    }

    /// <summary>A THEN / ELSE value as the CASE editor types it: quoted text and numbers as written, anything else as =SQL.</summary>
    private string ResultText(ScalarExpression e) => e switch
    {
        StringLiteral or IntegerLiteral or NumericLiteral or NullLiteral => Text(e),
        _ => "=" + Text(e)
    };

    // ───────────────────────────── conditions ─────────────────────────────

    /// <summary>
    /// A WHERE / HAVING / ON / WHEN condition as a list joined by AND / OR. Written without brackets,
    /// the list means the same (AND binds tighter than OR either way); a bracketed group the list
    /// can't express is kept as written.
    /// </summary>
    private List<Condition> Conditions(Scope scope, BooleanExpression e, string? context, bool subqueries, bool having)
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

            var condition = Predicate(scope, x, subqueries, having);
            if (condition == null)
            {
                condition = new Condition
                {
                    Left = scope.Block.AllColumns().FirstOrDefault() ?? throw new KeepWhole("a condition can't be shown and the sources have no known columns"),
                    Raw = Text(x)
                };
                if (context != null) _notes.Add($"{_query.Label(scope.Block)} {context}: kept as written: {condition.Raw}");
            }
            condition.Connector = connector;
            list.Add(condition);
        }
        Walk(e, "AND");
        return list;
    }

    /// <summary>A single comparison the builder can show, or null.</summary>
    /// <summary>Two columns compared, with one COLLATE (or the same one on both sides).</summary>
    private static (ColumnRef Left, ColumnRef Right, string Collation)? Collated(Scope scope, BooleanComparisonExpression comparison)
    {
        var first = (comparison.FirstExpression as PrimaryExpression)?.Collation?.Value;
        var second = (comparison.SecondExpression as PrimaryExpression)?.Collation?.Value;
        if ((first ?? second) is not { } collation || (first != null && second != null && first != second)) return null;
        if (scope.Column(comparison.FirstExpression, ignoreCollation: true) is not { } left ||
            scope.Column(comparison.SecondExpression, ignoreCollation: true) is not { } right) return null;
        return (left, right, collation);
    }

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

                // a.x = b.y COLLATE c (either side): a column comparison with a collation.
                if (!having && Collated(scope, comparison) is { } collated)
                    return new Condition { Left = collated.Left, RightColumn = collated.Right, Op = op.Value, Collation = collated.Collation };

                if (Operand(scope, comparison.FirstExpression, having) is ({ } left, var agg))
                {
                    var condition = new Condition { Left = left, Agg = agg, Op = op.Value };
                    if (!having && scope.Column(comparison.SecondExpression) is { } right) condition.RightColumn = right;
                    else condition.Value = ValueText(comparison.SecondExpression, left, numeric: agg is Aggregate.Count or Aggregate.CountDistinct);
                    return condition;
                }
                // value = column: turn it round
                if (!having && scope.Column(comparison.SecondExpression) is { } column)
                    return new Condition { Left = column, Op = Mirror(op.Value), Value = ValueText(comparison.FirstExpression, column) };
                return null;
            }

            case BooleanIsNullExpression isNull when Operand(scope, isNull.Expression, having) is ({ } left, var agg):
                return new Condition { Left = left, Agg = agg, Op = isNull.IsNot ? CompareOp.IsNotNull : CompareOp.IsNull };

            case LikePredicate like when like.EscapeExpression == null && scope.Column(like.FirstExpression) is { } left:
                return new Condition { Left = left, Op = like.NotDefined ? CompareOp.NotLike : CompareOp.Like, Value = ValueText(like.SecondExpression, left) };

            case InPredicate @in when scope.Column(@in.Expression) is { } left:
                if (@in.Subquery != null)
                    return subqueries
                        ? new Condition { Left = left, Op = @in.NotDefined ? CompareOp.NotInSubquery : CompareOp.InSubquery, Subquery = Subselect(scope.Block, @in.Subquery.QueryExpression) }
                        : null;
                if (@in.Values.Any(v => v is not Literal)) return null;
                return new Condition
                {
                    Left = left,
                    Op = @in.NotDefined ? CompareOp.NotIn : CompareOp.In,
                    Value = string.Join(", ", @in.Values.Select(v => ValueText(v, left)))
                };

            case BooleanTernaryExpression { TernaryExpressionType: BooleanTernaryExpressionType.Between } between
                when scope.Column(between.FirstExpression) is { } left:
                return new Condition
                {
                    Left = left,
                    Op = CompareOp.Between,
                    Value = ValueText(between.SecondExpression, left),
                    Value2 = ValueText(between.ThirdExpression, left)
                };

            case ExistsPredicate exists when subqueries && scope.Block.AllColumns().FirstOrDefault() is { } any:
                return new Condition { Left = any, Op = CompareOp.Exists, Subquery = Subselect(scope.Block, exists.Subquery.QueryExpression) };

            case BooleanNotExpression { Expression: ExistsPredicate exists } when subqueries && scope.Block.AllColumns().FirstOrDefault() is { } any:
                return new Condition { Left = any, Op = CompareOp.NotExists, Subquery = Subselect(scope.Block, exists.Subquery.QueryExpression) };

            default:
                return null;
        }
    }

    /// <summary>The left side of a condition: a column, or in HAVING also an aggregate of one.</summary>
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
    /// A value as the builder types it, so the generated SQL is the same as the original: text
    /// literals stay quoted as written, numbers stay bare where the column is numeric, and
    /// everything else (numbers on other columns, functions, expressions) becomes =SQL.
    /// </summary>
    private string ValueText(ScalarExpression e, ColumnRef column, bool numeric = false)
    {
        if (e is StringLiteral) return Text(e);
        if (e is NullLiteral) return "NULL";
        var text = Text(e);
        var numericColumn = numeric || SqlGenerator.IsNumericType(column.Table.Column(column.Column)?.Type ?? "");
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
