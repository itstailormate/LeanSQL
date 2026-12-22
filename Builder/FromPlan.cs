namespace LeanSQL.Builder;

/// <summary>
/// One source after the first source in the FROM clause. If <paramref name="Join"/> is null, the source has no ON clause:
/// it is an APPLY, or a CROSS JOIN if <paramref name="Apply"/> is None.
/// </summary>
public sealed record FromStep(BuilderTable Table, JoinKind? Join, ApplyKind Apply, IReadOnlyList<Condition> Conditions);

/// <summary>
/// The sequence of the sources in the FROM clause. Each ON clause and each APPLY uses only sources that are already in the
/// clause. <paramref name="NotWritten"/> has the joins that have no ON clause to go to. The app shows them to the user.
/// </summary>
public sealed record FromPlan(BuilderTable Root, IReadOnlyList<FromStep> Steps, IReadOnlyList<Join> NotWritten)
{
    public static FromPlan For(QueryBlock block) => new Planner(block).Plan();

    /// <summary>
    /// Follows the joins in their sequence. If a join goes in the opposite direction, the planner turns it (LEFT ↔ RIGHT).
    /// If the two sources of a join are already in the clause (a loop), its conditions go to the ON clause of the later source.
    /// Sources without a join become CROSS JOINs.
    /// <para>
    /// In a block with an APPLY, or with a RIGHT or FULL join, a joined source waits for the sources before it. Thus, the written
    /// sequence stays. A different sequence can return different rows. With only INNER, LEFT and CROSS joins, it cannot.
    /// </para>
    /// </summary>
    private sealed class Planner(QueryBlock block)
    {
        private readonly List<BuilderTable> _placed = new();
        private readonly List<FromStep> _steps = new();
        private readonly Dictionary<BuilderTable, List<Condition>> _on = new();
        private readonly List<Join> _pending = block.Joins.ToList();
        private readonly List<Join> _notWritten = new();
        private readonly bool _keepsOrder = block.Tables.Any(t => t.Apply != ApplyKind.None) ||
                                            block.Joins.Any(j => j.Kind is JoinKind.Right or JoinKind.Full);

        public FromPlan Plan()
        {
            // An APPLY needs a source before it. If only APPLYs stay, the first one that reads no source starts the clause.
            var root = block.Tables.FirstOrDefault(t => t.Apply == ApplyKind.None)
                ?? block.Tables.FirstOrDefault(t => t.Call?.Reads.Any() != true)
                ?? block.Tables[0];
            _placed.Add(root);

            while (true)
            {
                while (PlaceJoins()) { }
                var rest = block.Tables.Where(t => !IsPlaced(t)).ToList();
                if (rest.Count == 0) break;

                var next = NextJoin();
                if (rest.FirstOrDefault(IsFree) is { } free && (next == null || !GoesBefore(next, free))) PlaceAlone(free);
                else if (next != null) PlaceJoined(next);
                else PlaceAlone(rest.FirstOrDefault(t => t.Apply == ApplyKind.None)
                    ?? rest.FirstOrDefault(t => t.Call == null) // a subselect waits for all the sources before it, but it seldom reads all
                    ?? rest[0]);
            }
            return new FromPlan(root, _steps, _notWritten);
        }

        private bool IsPlaced(BuilderTable table) => _placed.Contains(table);

        // ───────────────────────────── joins ─────────────────────────────

        /// <summary>Goes through the joins one time. Returns false if no join can go on.</summary>
        private bool PlaceJoins()
        {
            var progress = false;
            foreach (var join in _pending.ToList())
            {
                if (IsPlaced(join.First) && IsPlaced(join.Second)) AddToLaterSource(join);
                else if (HasNewSource(join) && !Waits(join)) PlaceJoined(join);
                else continue;
                progress = true;
            }
            return progress;
        }

        /// <summary>One side is in the clause, and the other side can get an ON clause (an APPLY cannot).</summary>
        private bool HasNewSource(Join join) => IsPlaced(join.First) != IsPlaced(join.Second) && NewSource(join).Apply == ApplyKind.None;

        private BuilderTable NewSource(Join join) => IsPlaced(join.First) ? join.Second : join.First;

        private static BuilderTable Other(Join join, BuilderTable table) => join.First == table ? join.Second : join.First;

        /// <summary>The new source of the join must wait, because the clause must have a different source first.</summary>
        private bool Waits(Join join)
        {
            if (UsesLaterSource(join)) return true;
            if (!_keepsOrder) return false;
            var source = NewSource(join);
            return block.Tables.TakeWhile(t => t != source).Any(t => !IsPlaced(t) && !t.ReadsFrom(source)) ||
                   _pending.Any(j => j.Touches(source) && WaitsForApply(source, Other(j, source)));
        }

        /// <summary>The source has a join with an APPLY that can go in the clause before it.</summary>
        private bool WaitsForApply(BuilderTable source, BuilderTable other) =>
            other.Apply != ApplyKind.None && !IsPlaced(other) && block.CanJoin(source, other);

        /// <summary>
        /// The ON clause of the new source uses a third source that is not in the clause yet. All joins between the new source and
        /// the sources in the clause go to that ON clause.
        /// </summary>
        private bool UsesLaterSource(Join join)
        {
            var source = NewSource(join);
            var conditions = _pending.Where(j => j.Touches(source) && IsPlaced(Other(j, source))).SelectMany(j => j.Conditions).ToList();
            return block.Tables.Any(t => t != source && !IsPlaced(t) && conditions.Any(c => c.References(t)));
        }

        /// <summary>
        /// The source of the join is before the APPLY in the block, and it does not need an APPLY. Thus, an APPLY that the user adds
        /// last does not go before a join that is already there.
        /// </summary>
        private bool GoesBefore(Join join, BuilderTable free)
        {
            var source = NewSource(join);
            return free.Apply != ApplyKind.None && !UsesLaterSource(join) &&
                   block.Tables.IndexOf(source) < block.Tables.IndexOf(free) &&
                   !_pending.Any(j => j.Touches(source) && WaitsForApply(source, Other(j, source)));
        }

        /// <summary>If all sources wait for each other: the join that can go on, preferably with a correct ON clause.</summary>
        private Join? NextJoin() => _pending.Where(HasNewSource).OrderBy(j => UsesLaterSource(j)).FirstOrDefault();

        private void PlaceJoined(Join join)
        {
            var source = NewSource(join);
            var kind = IsPlaced(join.First) ? join.Kind : Flip(join.Kind);
            var conditions = join.Conditions.Select(c => c.Clone()).ToList();
            _pending.Remove(join);
            _placed.Add(source);
            _on[source] = conditions;
            _steps.Add(new FromStep(source, kind, ApplyKind.None, conditions));
        }

        private void AddToLaterSource(Join join)
        {
            _pending.Remove(join);
            var later = _placed.IndexOf(join.First) > _placed.IndexOf(join.Second) ? join.First : join.Second;
            if (!_on.TryGetValue(later, out var conditions))
            {
                _notWritten.Add(join); // an APPLY or a CROSS JOIN: there is no ON clause for the conditions
                return;
            }
            conditions.AddRange(join.Conditions.Select((c, i) =>
            {
                var copy = c.Clone();
                if (i == 0) copy.Connector = "AND";
                return copy;
            }));
        }

        private static JoinKind Flip(JoinKind kind) => kind switch
        {
            JoinKind.Left => JoinKind.Right,
            JoinKind.Right => JoinKind.Left,
            _ => kind
        };

        // ───────────────────────────── sources without an ON clause ─────────────────────────────

        /// <summary>
        /// The source can go in the clause now, without a join: an APPLY that has all the sources that it reads, or a source that
        /// no join links to the clause.
        /// </summary>
        private bool IsFree(BuilderTable table)
        {
            if (table.Apply == ApplyKind.None) return !IsLinked(table);
            return table.Call is { } call
                ? call.Reads.All(IsPlaced)
                // A subselect can read each source before it. A call that reads the subselect must come after it.
                : block.Tables.TakeWhile(t => t != table).All(t => IsPlaced(t) || t.ReadsFrom(table));
        }

        /// <summary>Joins link the source to a source in the clause, or to an APPLY that is not in the clause yet.</summary>
        private bool IsLinked(BuilderTable start)
        {
            var found = new List<BuilderTable> { start };
            for (var i = 0; i < found.Count; i++)
            {
                var table = found[i];
                foreach (var other in _pending.Where(j => j.Touches(table)).Select(j => Other(j, table)))
                {
                    if (IsPlaced(other) || other.Apply != ApplyKind.None) return true;
                    if (!found.Contains(other)) found.Add(other);
                }
            }
            return false;
        }

        private void PlaceAlone(BuilderTable table)
        {
            _placed.Add(table);
            _steps.Add(new FromStep(table, null, table.Apply, Array.Empty<Condition>()));
        }
    }
}
