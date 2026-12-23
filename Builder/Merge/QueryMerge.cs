using System.Diagnostics.CodeAnalysis;

namespace LeanSQL.Builder.Merge;

/// <summary>
/// Uses a query in a different one, as a CTE, a subselect, a filter or a UNION part. The merge operates on copies. Thus, the two queries
/// never change, and the SQL that the window shows is the SQL that the user gets. Pure.
/// </summary>
public sealed class QueryMerge
{
    private const int MaxNameLength = 128;
    private const int MaxSuggestedLength = 100; // a number after it must also fit

    private readonly AddedQuery _added;

    private QueryMerge(AddedQuery added, IReadOnlyList<QueryBlock> targets)
    {
        (_added, Targets) = (added, targets);
        Cte = new SourceUse(added, isCte: true);
        Subselect = new SourceUse(added, isCte: false);
        Filter = new FilterUse(added);
        Union = new UnionUse(added);
    }

    /// <summary>Prepares the two queries. Returns false if one of them cannot take part, with the reason in words for the user.</summary>
    /// <param name="to">The query that gets the other one. It can be empty.</param>
    /// <param name="readsOtherDatabases">False for Azure SQL Database, which has no names such as SalesDb.dbo.Orders.</param>
    public static bool TryPrepare(Query from, string fromTitle, Query to, string toTitle, bool readsOtherDatabases,
        [NotNullWhen(true)] out QueryMerge? merge, [NotNullWhen(false)] out string? whyNot)
    {
        (merge, whyNot) = (null, null);
        try
        {
            var added = AddedQuery.Prepare(new MergePair(from, fromTitle, to, toTitle), readsOtherDatabases);
            var targets = TargetsIn(to);
            if (targets.Count == 0) throw new MergeRefused($"All parts of {toTitle} are kept as SQL, so there is no canvas for the box.");
            merge = new QueryMerge(added, targets);
            return true;
        }
        catch (MergeRefused refused)
        {
            whyNot = refused.Message;
            return false;
        }
    }

    /// <summary>The blocks of a query that can get the other query. A SELECT that is kept as written cannot.</summary>
    public static IReadOnlyList<QueryBlock> TargetsIn(Query to) => to.AllBlocks().Where(b => !b.IsRaw).ToList();

    public IReadOnlyList<QueryBlock> Targets { get; }

    /// <summary>The columns of the added query. Empty if the app does not know them.</summary>
    public IReadOnlyList<BuilderColumn> Columns => _added.Columns;

    public SourceUse Cte { get; }
    public SourceUse Subselect { get; }
    public FilterUse Filter { get; }
    public UnionUse Union { get; }

    /// <summary>What is wrong with the name of the new CTE or subselect. Null if there is nothing wrong.</summary>
    public string? NameProblem(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Type a name.";
        if (name.Length > MaxNameLength) return $"Use {MaxNameLength} characters or fewer.";
        return _added.TakenNames.Contains(name) ? $"{name} is already used. Type a different name." : null;
    }

    /// <summary>A free name: the title of the query without spaces.</summary>
    public string SuggestedName() =>
        Free(string.Concat(_added.Pair.FromTitle.Where(char.IsLetterOrDigit).Take(MaxSuggestedLength)), n => NameProblem(n) != null);

    /// <summary>The name, or the name with the first number that makes it free.</summary>
    internal static string Free(string name, Func<string, bool> isTaken)
    {
        if (!isTaken(name)) return name;
        for (var n = 2; ; n++)
            if (!isTaken($"{name}{n}")) return $"{name}{n}";
    }
}
