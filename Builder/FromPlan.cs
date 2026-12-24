namespace LeanSQL.Builder;

/// <summary>
/// One source after the first source in the FROM clause. If <paramref name="Join"/> is null, the source has no ON clause:
/// it is an APPLY or a CROSS JOIN (refer to <see cref="BuilderTable.Apply"/>). If not, <paramref name="Joins"/> go into its one ON clause.
/// </summary>
public sealed record FromStep(BuilderTable Table, JoinKind? Join, IReadOnlyList<Join> Joins);

/// <summary>
/// The FROM clause of a block. First, the plan sets the sequence of the sources. Then each join goes to the ON clause of its
/// later source. <paramref name="NotWritten"/> has the joins whose later source has no ON clause. The app shows them to the user.
/// </summary>
public sealed record FromPlan(BuilderTable Root, IReadOnlyList<FromStep> Steps, IReadOnlyList<Join> NotWritten)
{
    public static FromPlan For(QueryBlock block) => For(block, block.Joins);

    private static FromPlan For(QueryBlock block, IReadOnlyList<Join> all)
    {
        var sources = new Sequence(block, all).Sources();
        var steps = new List<FromStep>();
        var notWritten = new List<Join>();
        for (var i = 1; i < sources.Count; i++)
        {
            var source = sources[i];
            var earlier = sources.Take(i).ToList();
            var joins = all.Where(j => j.Touches(source) && earlier.Contains(j.Other(source))).ToList();
            if (source.Apply == ApplyKind.None && joins.Count > 0)
            {
                steps.Add(new FromStep(source, KindFor(joins[0], source), joins));
                continue;
            }
            steps.Add(new FromStep(source, null, Array.Empty<Join>()));
            notWritten.AddRange(joins); // an APPLY has no ON clause
        }
        return new FromPlan(sources[0], steps, notWritten);
    }

    /// <summary>The type of the join when <paramref name="later"/> is on its right side (LEFT ↔ RIGHT if it is the first source).</summary>
    private static JoinKind KindFor(Join join, BuilderTable later) => Mirror(join, later, join.Kind);

    /// <summary>The same in the other direction gives the type of the join for a type in the SQL.</summary>
    private static JoinKind Mirror(Join join, BuilderTable later, JoinKind kind) => kind switch
    {
        JoinKind.Left when join.First == later => JoinKind.Right,
        JoinKind.Right when join.First == later => JoinKind.Left,
        _ => kind
    };

    /// <summary>
    /// One ON clause has one type. Thus, the other joins in the ON clause of <paramref name="edited"/> get its type. Returns the type in
    /// the SQL, and the joins that changed.
    /// </summary>
    public static (JoinKind Kind, IReadOnlyList<Join> Changed) ShareKind(QueryBlock block, Join edited)
    {
        if (For(block).Steps.FirstOrDefault(s => s.Joins.Contains(edited)) is not { } step) return (edited.Kind, Array.Empty<Join>());
        var kind = KindFor(edited, step.Table);
        var changed = step.Joins.Where(j => KindFor(j, step.Table) != kind).ToList();
        foreach (var join in changed) join.Kind = Mirror(join, step.Table, kind);
        return (kind, changed);
    }

    /// <summary>The type that a new join starts with: the type of the ON clause that it goes to. INNER if it gets its own ON clause.</summary>
    public static JoinKind KindForNew(QueryBlock block, Join draft) =>
        For(block, block.Joins.Append(draft).ToList()).Steps.FirstOrDefault(s => s.Joins.Contains(draft)) is { Joins.Count: > 1, Join: { } kind } step
            ? Mirror(draft, step.Table, kind)
            : JoinKind.Inner;

    /// <summary>
    /// The sequence of the sources. Each source goes in as soon as it is ready, and the sources of the block are tried in their own
    /// sequence. Thus, an opened query keeps the sequence that the user wrote. This is important for RIGHT and FULL joins:
    /// a different sequence can return different rows.
    /// </summary>
    private sealed class Sequence(QueryBlock block, IReadOnlyList<Join> joins)
    {
        private readonly List<BuilderTable> _placed = new();

        public IReadOnlyList<BuilderTable> Sources()
        {
            // An APPLY needs a source before it. If only APPLYs stay, the first one that reads no source starts the clause.
            _placed.Add(block.Tables.FirstOrDefault(t => t.Apply == ApplyKind.None)
                ?? block.Tables.FirstOrDefault(t => t.Call?.Reads.Any() != true)
                ?? block.Tables[0]);

            while (block.Tables.Where(t => !IsPlaced(t)).ToList() is { Count: > 0 } rest) _placed.Add(Next(rest));
            return _placed;
        }

        private BuilderTable Next(IReadOnlyList<BuilderTable> rest) =>
            rest.FirstOrDefault(IsReady)
            // The sources wait for each other. Take the one that does the least damage.
            ?? rest.FirstOrDefault(t => IsJoined(t) && HasOnSources(t))
            ?? rest.FirstOrDefault(IsJoined)
            ?? rest.FirstOrDefault(t => t.Apply == ApplyKind.None)
            ?? rest.FirstOrDefault(t => t.Call == null) // a subselect waits for all the sources before it, but it seldom reads all
            ?? rest[0];

        private bool IsPlaced(BuilderTable table) => _placed.Contains(table);

        private IEnumerable<Join> JoinsOf(BuilderTable table) => joins.Where(j => j.Touches(table));

        private bool IsReady(BuilderTable table)
        {
            if (table.Call is { } call) return call.Reads.All(IsPlaced);
            // A subselect with APPLY can read each source before it. A call that reads the subselect must come after it.
            if (table.Apply != ApplyKind.None)
                return block.Tables.TakeWhile(t => t != table).All(t => IsPlaced(t) || t.ReadsFrom(table));
            return IsJoined(table) ? HasOnSources(table) && HasApplies(table) : !IsLinked(table);
        }

        /// <summary>A join attaches the source to a source in the clause, and it can have an ON clause.</summary>
        private bool IsJoined(BuilderTable table) =>
            table.Apply == ApplyKind.None && JoinsOf(table).Any(j => IsPlaced(j.Other(table)));

        /// <summary>The ON clause that the source gets now uses only sources that are in the clause.</summary>
        private bool HasOnSources(BuilderTable table) =>
            JoinsOf(table).Where(j => IsPlaced(j.Other(table)))
                .SelectMany(j => j.Conditions).SelectMany(c => c.UsedColumns)
                .All(c => c.Table == table || IsPlaced(c.Table));

        /// <summary>The APPLYs that the source has a join with are in the clause. An APPLY has no ON clause, so it must be first.</summary>
        private bool HasApplies(BuilderTable table) =>
            JoinsOf(table).Select(j => j.Other(table)).All(o => o.Apply == ApplyKind.None || IsPlaced(o) || !block.CanJoin(table, o));

        /// <summary>Joins link the source to the clause or to an APPLY, directly or through other sources. If not, it is a CROSS JOIN.</summary>
        private bool IsLinked(BuilderTable start)
        {
            var found = new List<BuilderTable> { start };
            for (var i = 0; i < found.Count; i++)
            {
                var table = found[i];
                foreach (var other in JoinsOf(table).Select(j => j.Other(table)))
                {
                    if (IsPlaced(other) || other.Apply != ApplyKind.None) return true;
                    if (!found.Contains(other)) found.Add(other);
                }
            }
            return false;
        }
    }
}
