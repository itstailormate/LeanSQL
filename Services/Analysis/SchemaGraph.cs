namespace LeanSQL.Services.Analysis;

/// <summary>One group of FK-connected tables: object ids per layer, left to right; referenced tables sit further right.</summary>
public sealed record MapGroup(string Name, IReadOnlyList<IReadOnlyList<int>> Layers)
{
    public int Count => Layers.Sum(l => l.Count);
}

/// <summary>What the schema map draws: the groups (largest first) and the tables with no links.</summary>
public sealed record SchemaLayout(IReadOnlyList<MapGroup> Groups, IReadOnlyList<int> NoLinks, bool TooBig)
{
    public int LinkedTables => Groups.Sum(g => g.Count);
}

/// <summary>
/// The schema map's structure from real foreign keys, plus guessed links where the Database Analyzer setting says they
/// count. Self-references are drawn as loops but don't link a table to anything here. Pure.
/// </summary>
public static class SchemaGraph
{
    public const int BigMapLimit = 400;
    public const int MostReferencedCount = 20;

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Child → parent pairs between different tables, each pair once: the real foreign keys, plus <paramref name="guessed"/>
    /// when guessed links count as links (Database Analyzer setting).
    /// </summary>
    private static List<(int Child, int Parent)> Edges(DatabasePicture p, IReadOnlySet<int>? only, IEnumerable<(int Child, int Parent)>? guessed) =>
        p.ForeignKeys.Select(f => (Child: f.ChildId, Parent: f.ParentId))
            .Concat(guessed ?? [])
            .Where(e => e.Child != e.Parent && (only == null || (only.Contains(e.Child) && only.Contains(e.Parent))))
            .Distinct()
            .ToList();

    /// <summary>Tables referenced by others (self-references don't count): most first, then more rows, then name.</summary>
    public static IReadOnlyList<(int ObjectId, int Incoming)> MostReferenced(DatabasePicture p, int top = MostReferencedCount) =>
        p.ForeignKeys.Where(f => !f.IsSelf && p.Table(f.ParentId) != null && p.Table(f.ChildId) != null)
            .GroupBy(f => f.ParentId)
            .Select(g => (ObjectId: g.Key, Incoming: g.Count()))
            .OrderByDescending(x => x.Incoming)
            .ThenByDescending(x => p.Table(x.ObjectId)!.Rows)
            .ThenBy(x => p.Table(x.ObjectId)!.FullName, Names)
            .Take(top)
            .ToList();

    public static SchemaLayout Whole(DatabasePicture p, IEnumerable<(int Child, int Parent)>? guessed = null) => Layout(p, null, guessed);

    /// <summary>
    /// The centre, the tables it reaches following foreign keys outward (what it references, what those reference, …) and,
    /// separately, inward (what references it, what references those, …), each up to <paramref name="steps"/>. The two
    /// directions never mix, so tables that merely share a referenced table with the centre stay out.
    /// </summary>
    public static IReadOnlySet<int> Around(DatabasePicture p, int centre, int steps, IEnumerable<(int Child, int Parent)>? guessed = null)
    {
        var edges = Edges(p, null, guessed);
        var outgoing = edges.ToLookup(e => e.Child, e => e.Parent);
        var incoming = edges.ToLookup(e => e.Parent, e => e.Child);
        var result = new HashSet<int> { centre };
        Walk(outgoing);
        Walk(incoming);
        return result;

        void Walk(ILookup<int, int> next)
        {
            var seen = new HashSet<int> { centre };
            var frontier = new List<int> { centre };
            for (var step = 0; step < steps && frontier.Count > 0; step++)
            {
                var following = new List<int>();
                foreach (var id in frontier)
                    foreach (var n in next[id])
                        if (seen.Add(n)) following.Add(n);
                result.UnionWith(following);
                frontier = following;
            }
        }
    }

    /// <summary>Groups, layers and No links for the whole picture, or for the tables in <paramref name="only"/>.</summary>
    public static SchemaLayout Layout(DatabasePicture p, IReadOnlySet<int>? only = null, IEnumerable<(int Child, int Parent)>? guessed = null)
    {
        var tables = p.Tables.Where(t => only == null || only.Contains(t.ObjectId)).ToList();
        var edges = Edges(p, only, guessed);
        var linked = edges.SelectMany(e => new[] { e.Child, e.Parent }).ToHashSet();

        var noLinks = tables.Where(t => !linked.Contains(t.ObjectId))
            .OrderBy(t => t.FullName, Names).Select(t => t.ObjectId).ToList();

        // Connected components (union-find).
        var parent = linked.ToDictionary(id => id, id => id);
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        foreach (var (c, pa) in edges) parent[Find(c)] = Find(pa);

        // Each edge belongs to its child's group; sort them once rather than scanning every edge per group.
        var edgesByGroup = edges.ToLookup(e => Find(e.Child));
        var groups = linked.GroupBy(Find)
            .Select(g => BuildGroup(p, g.ToHashSet(), edgesByGroup[g.Key].ToList()))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Name, Names)
            .ToList();

        return new SchemaLayout(groups, noLinks, linked.Count > BigMapLimit);
    }

    private static MapGroup BuildGroup(DatabasePicture p, HashSet<int> members, List<(int Child, int Parent)> edges)
    {
        var incomingCount = edges.GroupBy(e => e.Parent).ToDictionary(g => g.Key, g => g.Count());
        var name = members
            .Select(id => p.Table(id)!)
            .OrderByDescending(t => incomingCount.GetValueOrDefault(t.ObjectId))
            .ThenByDescending(t => t.Rows)
            .ThenBy(t => t.FullName, Names)
            .First().FullName;

        var dag = WithoutCycles(members, edges);
        var layers = Layers(p, members, dag);
        Order(layers, dag);
        return new MapGroup(name, layers.Select(l => (IReadOnlyList<int>)l).ToList());
    }

    /// <summary>Drops the edges that close a cycle (DFS back edges, visiting in object-id order so the result is stable).</summary>
    private static List<(int Child, int Parent)> WithoutCycles(HashSet<int> members, List<(int Child, int Parent)> edges)
    {
        var next = edges.ToLookup(e => e.Child, e => e.Parent);
        var state = new Dictionary<int, int>(); // 1 = on the stack, 2 = done
        var back = new HashSet<(int, int)>();
        foreach (var start in members.Order())
        {
            if (state.ContainsKey(start)) continue;
            // Iterative DFS: (node, its targets, index of the next target).
            var stack = new Stack<(int Node, int[] Targets, int Index)>();
            state[start] = 1;
            stack.Push((start, next[start].Order().ToArray(), 0));
            while (stack.Count > 0)
            {
                var (node, targets, index) = stack.Pop();
                if (index < targets.Length)
                {
                    stack.Push((node, targets, index + 1));
                    var t = targets[index];
                    if (!state.TryGetValue(t, out var s))
                    {
                        state[t] = 1;
                        stack.Push((t, next[t].Order().ToArray(), 0));
                    }
                    else if (s == 1) back.Add((node, t));
                }
                else state[node] = 2;
            }
        }
        return edges.Where(e => !back.Contains(e)).ToList();
    }

    /// <summary>Longest path from the tables nothing references: a referenced table sits right of everything referencing it.</summary>
    private static List<List<int>> Layers(DatabasePicture p, HashSet<int> members, List<(int Child, int Parent)> dag)
    {
        var layer = members.ToDictionary(id => id, _ => 0);
        var indegree = members.ToDictionary(id => id, _ => 0);
        foreach (var (_, pa) in dag) indegree[pa]++;
        var next = dag.ToLookup(e => e.Child, e => e.Parent);
        var ready = new Queue<int>(members.Where(id => indegree[id] == 0).Order());
        while (ready.Count > 0)
        {
            var id = ready.Dequeue();
            foreach (var pa in next[id])
            {
                layer[pa] = Math.Max(layer[pa], layer[id] + 1);
                if (--indegree[pa] == 0) ready.Enqueue(pa);
            }
        }
        return layer.GroupBy(kv => kv.Value).OrderBy(g => g.Key)
            .Select(g => g.Select(kv => kv.Key).OrderBy(id => p.Table(id)!.FullName, Names).ToList())
            .ToList();
    }

    /// <summary>Two barycentre sweeps (left to right, then right to left) to cut line crossings between neighbouring layers.</summary>
    private static void Order(List<List<int>> layers, List<(int Child, int Parent)> dag)
    {
        var neighbours = dag.SelectMany(e => new[] { (A: e.Child, B: e.Parent), (A: e.Parent, B: e.Child) })
            .ToLookup(x => x.A, x => x.B);

        for (var i = 1; i < layers.Count; i++) Sweep(layers[i], layers[i - 1]);
        for (var i = layers.Count - 2; i >= 0; i--) Sweep(layers[i], layers[i + 1]);

        void Sweep(List<int> layer, List<int> fixedLayer)
        {
            var at = fixedLayer.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => (double)x.i);
            var keyed = layer.Select((id, i) =>
            {
                var near = neighbours[id].Where(at.ContainsKey).Select(n => at[n]).ToList();
                return (Id: id, Key: near.Count > 0 ? near.Average() : i, Was: i);
            }).OrderBy(x => x.Key).ThenBy(x => x.Was).Select(x => x.Id).ToList();
            layer.Clear();
            layer.AddRange(keyed);
        }
    }
}
