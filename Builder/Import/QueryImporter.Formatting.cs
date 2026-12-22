using System.Text;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeanSQL.Builder.Import;

/// <summary>Reads formatting wrappers (CONVERT, COALESCE, YEAR, SOMONTH, …) back into formatting steps.</summary>
internal sealed partial class QueryImporter
{
    /// <summary>
    /// Removes the formatting wrappers from an expression, starting with the outermost wrapper. The wrappers are: x
    /// COLLATE c, CONVERT / TRY_CONVERT,
    /// CAST / TRY_CAST, COALESCE(x, …), DATEPART(unit, x), YEAR / MONTH / DAY(x), EOMONTH(x), and the
    /// SO… / EO… forms that the builder writes. Returns the steps (innermost first) and the expression in them.
    /// </summary>
    private (List<FormatStep> Steps, ScalarExpression Core) Unwrap(ScalarExpression e)
    {
        var outer = new List<FormatStep>();
        while (true)
        {
            while (e is ParenthesisExpression { Collation: null } p) e = p.Expression;

            // The COLLATE of a column is the last step. Then Scope.Column(…, ignoreCollation) reads the column.
            if (e is PrimaryExpression { Collation: { } collation })
            {
                outer.Add(new FormatStep { Kind = FormatKind.Collate, Collation = collation.Value });
                if (e is ColumnReferenceExpression) break;
                if (e is ParenthesisExpression wrapped) { e = wrapped.Expression; continue; }
            }

            if (Step(e) is ({ } step, { } inner))
            {
                outer.Add(step);
                e = inner;
                continue;
            }
            break;
        }
        outer.Reverse();
        return (outer, e);
    }

    /// <summary>The outermost formatting step of an expression, and the expression in it. Returns nulls if there is no step.</summary>
    private (FormatStep?, ScalarExpression?) Step(ScalarExpression e)
    {
        // Examine the SO… / EO… forms first. EOQUARTER is an EOMONTH around a date that is not a separate value.
        if (TimePattern(e) is ({ } patternUnit, { } patternValue))
            return (new FormatStep { Kind = FormatKind.Time, Unit = patternUnit }, patternValue);

        return e switch
        {
            ConvertCall c => (new FormatStep { Kind = FormatKind.Convert, Type = Text(c.DataType), Style = c.Style == null ? "" : Text(c.Style) }, c.Parameter),
            TryConvertCall c => (new FormatStep { Kind = FormatKind.TryConvert, Type = Text(c.DataType), Style = c.Style == null ? "" : Text(c.Style) }, c.Parameter),
            CastCall c => (new FormatStep { Kind = FormatKind.Cast, Type = Text(c.DataType) }, c.Parameter),
            TryCastCall c => (new FormatStep { Kind = FormatKind.TryCast, Type = Text(c.DataType) }, c.Parameter),
            CoalesceExpression { Expressions.Count: >= 2 } c =>
                (new FormatStep { Kind = FormatKind.Coalesce, Fallbacks = string.Join(", ", c.Expressions.Skip(1).Select(ResultText)) }, c.Expressions[0]),
            FunctionCall { CallTarget: null, OverClause: null } call when TimeOf(call) is ({ } unit, { } value) =>
                (new FormatStep { Kind = FormatKind.Time, Unit = unit }, value),
            _ => (null, null)
        };
    }

    /// <summary>DATEPART(unit, x), YEAR(x), MONTH(x), DAY(x), EOMONTH(x) as a time step.</summary>
    private static (TimeUnit?, ScalarExpression?) TimeOf(FunctionCall call)
    {
        var name = call.FunctionName.Value.ToUpperInvariant();
        if (name == "DATEPART" && call.Parameters.Count == 2 && UnitName(call.Parameters[0]) is { } partName)
        {
            TimeUnit? unit = partName switch
            {
                "SECOND" or "SS" or "S" => TimeUnit.Second,
                "MINUTE" or "MI" or "N" => TimeUnit.Minute,
                "HOUR" or "HH" => TimeUnit.Hour,
                "DAY" or "DD" or "D" => TimeUnit.Day,
                "ISO_WEEK" or "ISOWK" or "ISOWW" => TimeUnit.Week,
                "MONTH" or "MM" or "M" => TimeUnit.Month,
                "QUARTER" or "QQ" or "Q" => TimeUnit.Quarter,
                "YEAR" or "YY" or "YYYY" => TimeUnit.Year,
                _ => null
            };
            return (unit, unit == null ? null : call.Parameters[1]);
        }
        if (call.Parameters.Count != 1) return (null, null);
        TimeUnit? single = name switch
        {
            "YEAR" => TimeUnit.Year,
            "MONTH" => TimeUnit.Month,
            "DAY" => TimeUnit.Day,
            "EOMONTH" => TimeUnit.EoMonth,
            _ => null
        };
        return (single, single == null ? null : call.Parameters[0]);
    }

    /// <summary>
    /// The DATEPART unit as written (in upper case). This method reads the text of the unit, because the parser does not give all
    /// units as the same type of item. YEAR comes as a name of the column type. ISO_WEEK does not.
    /// </summary>
    private static string? UnitName(ScalarExpression unit)
    {
        if (unit is ColumnReferenceExpression { MultiPartIdentifier.Identifiers: { Count: 1 } part }) return part[0].Value.ToUpperInvariant();
        if (unit.ScriptTokenStream == null || unit.FirstTokenIndex < 0 || unit.LastTokenIndex < unit.FirstTokenIndex) return null;
        var text = string.Concat(Enumerable.Range(unit.FirstTokenIndex, unit.LastTokenIndex - unit.FirstTokenIndex + 1)
            .Select(i => unit.ScriptTokenStream[i].Text)).Trim();
        return text.Length > 0 && text.All(c => char.IsLetter(c) || c == '_') ? text.ToUpperInvariant() : null;
    }

    private static readonly TimeUnit[] PatternUnits =
        { TimeUnit.SoWeek, TimeUnit.EoWeek, TimeUnit.SoMonth, TimeUnit.SoQuarter, TimeUnit.EoQuarter, TimeUnit.SoYear, TimeUnit.EoYear };

    /// <summary>
    /// The SO… / EO… forms that the builder writes (for example DATEFROMPARTS(YEAR(x), MONTH(x), 1)). The match uses
    /// their text.
    /// </summary>
    private (TimeUnit?, ScalarExpression?) TimePattern(ScalarExpression e)
    {
        if (e is not FunctionCall) return (null, null);
        var text = Text(e);
        foreach (var unit in PatternUnits)
        {
            var match = TimeRegex(unit).Match(text);
            if (!match.Success) continue;
            var finder = new ExpressionFinder(this, Spacing().Replace(match.Groups["x"].Value, ""));
            e.Accept(finder);
            if (finder.Found != null) return (unit, finder.Found);
        }
        return (null, null);
    }

    private static readonly Dictionary<TimeUnit, Regex> TimeRegexes = new();

    /// <summary>
    /// The time form as a pattern. Spaces have no effect. The pattern captures the value where it occurs first.
    /// The value must then occur as the same text in all other positions.
    /// </summary>
    private static Regex TimeRegex(TimeUnit unit)
    {
        lock (TimeRegexes)
        {
            if (TimeRegexes.TryGetValue(unit, out var cached)) return cached;
            const char Mark = '\u0001';
            var parts = Formatting.Time(unit, Mark.ToString()).Split(Mark);
            var pattern = new StringBuilder("^");
            for (var i = 0; i < parts.Length; i++)
            {
                foreach (var ch in parts[i].Where(c => !char.IsWhiteSpace(c)))
                    pattern.Append(@"\s*").Append(Regex.Escape(ch.ToString()));
                pattern.Append(@"\s*");
                if (i < parts.Length - 1) pattern.Append(i == 0 ? "(?<x>.+?)" : @"\k<x>");
            }
            pattern.Append('$');
            return TimeRegexes[unit] = new Regex(pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.Singleline);
        }
    }

    /// <summary>Finds the expression in a time form by its text (spaces have no effect).</summary>
    private sealed class ExpressionFinder(QueryImporter importer, string text) : TSqlFragmentVisitor
    {
        public ScalarExpression? Found { get; private set; }

        public override void Visit(ScalarExpression node)
        {
            if (Found == null && string.Equals(Spacing().Replace(importer.Text(node), ""), text, StringComparison.OrdinalIgnoreCase))
                Found = node;
            base.Visit(node);
        }
    }
}
