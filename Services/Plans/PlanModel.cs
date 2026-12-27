namespace LeanSQL.Services.Plans;

/// <summary>One operator of a plan (a RelOp): its function, its cost, and the number of rows that it expected and got.</summary>
public sealed class PlanOperator
{
    public int NodeId { get; init; }
    public required string Physical { get; init; }
    public required string Logical { get; init; }

    /// <summary>The table and index that it reads, for example "OrderLine.PK_OrderLine". Null for operators that read no object.</summary>
    public string? Object { get; init; }

    /// <summary>The cost of this operator and all operators below it (in the units of the optimizer).</summary>
    public double SubtreeCost { get; init; }

    /// <summary>The cost of this operator alone: its subtree cost minus the cost of its inputs.</summary>
    public double OwnCost { get; internal set; }

    /// <summary><see cref="OwnCost"/> as a part (0–1) of the cost of the statement.</summary>
    public double CostShare { get; internal set; }

    /// <summary>The rows that the optimizer expected for all executions.</summary>
    public double EstimatedRows { get; init; }

    /// <summary>The rows that came out (only actual plans; added for all threads).</summary>
    public long? ActualRows { get; init; }

    public long? ActualExecutions { get; init; }
    public long? LogicalReads { get; init; }
    public string? ExecutionMode { get; init; }
    public bool Parallel { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public List<PlanOperator> Children { get; } = new();

    /// <summary>The rows that the arrow out of the operator shows: the actual rows if known, if not, the estimated rows.</summary>
    public double Rows => ActualRows ?? EstimatedRows;

    /// <summary>
    /// The error of the estimate (≥ 1, for an estimate that is too high or too low). Null without actual rows, or if
    /// there are too few rows to be important.
    /// </summary>
    public double? Misestimate
    {
        get
        {
            if (ActualRows is not { } actual) return null;
            var high = Math.Max(actual, EstimatedRows);
            if (high < 100) return null;
            return high / Math.Max(1, Math.Min(actual, EstimatedRows));
        }
    }

    public IEnumerable<PlanOperator> SelfAndDescendants() =>
        new[] { this }.Concat(Children.SelectMany(c => c.SelfAndDescendants()));
}

/// <summary>An index that SQL Server wants, from the MissingIndexes of the plan.</summary>
public sealed record MissingIndex(double Impact, string Database, string Schema, string Table,
    IReadOnlyList<string> Equality, IReadOnlyList<string> Inequality, IReadOnlyList<string> Include)
{
    public string TableName => $"{Schema}.{Table}";

    /// <summary>"dbo.OrderLine (OrderID) INCLUDE (Amount)".</summary>
    public string Describe() =>
        $"{Unbracket(Schema)}.{Unbracket(Table)} ({string.Join(", ", Equality.Concat(Inequality).Select(Unbracket))})" +
        (Include.Count > 0 ? $" INCLUDE ({string.Join(", ", Include.Select(Unbracket))})" : "");

    /// <summary>A CREATE INDEX for it: equality columns first, then inequality columns. The other columns are included.</summary>
    public string CreateStatement()
    {
        var keys = Equality.Concat(Inequality).ToList();
        var name = "IX_" + Unbracket(Table) + "_" + string.Join("_", keys.Select(Unbracket));
        if (name.Length > 120) name = name[..120];
        return $"CREATE NONCLUSTERED INDEX {Metadata.Quote(name)}\nON {Database}.{Schema}.{Table} ({string.Join(", ", keys)})" +
               (Include.Count > 0 ? $"\nINCLUDE ({string.Join(", ", Include)})" : "") + ";";
    }

    private static string Unbracket(string name) => name.StartsWith('[') && name.EndsWith(']') ? name[1..^1].Replace("]]", "]") : name;
}

public enum FindingKind { Cost, Estimate, Warning, Lookup }

/// <summary>An item in a plan that is worth a look. It points to the related operator.</summary>
public sealed record PlanFinding(FindingKind Kind, string Text, PlanOperator? Operator, bool Serious);

/// <summary>The plan of one statement.</summary>
public sealed class PlanStatement
{
    public required string Text { get; init; }
    public bool IsActual { get; init; }
    public double Cost { get; init; }
    public int? Dop { get; init; }
    public long? CompileMs { get; init; }
    public long? CpuMs { get; init; }
    public long? ElapsedMs { get; init; }
    public long? GrantedKb { get; init; }
    public long? UsedKb { get; init; }
    public PlanOperator? Root { get; init; }
    public IReadOnlyList<MissingIndex> MissingIndexes { get; init; } = Array.Empty<MissingIndex>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>The full ShowPlanXML document that it came from (the content of a .sqlplan file).</summary>
    public required string DocumentXml { get; init; }

    public IReadOnlyList<PlanFinding> Findings => _findings ??= PlanFindings.For(this);
    private IReadOnlyList<PlanFinding>? _findings;
}
