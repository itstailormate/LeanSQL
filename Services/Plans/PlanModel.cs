namespace LeanSQL.Services.Plans;

/// <summary>One operator of a plan (a RelOp): what it does, what it cost, and how many rows it expected and got.</summary>
public sealed class PlanOperator
{
    public int NodeId { get; init; }
    public required string Physical { get; init; }
    public required string Logical { get; init; }

    /// <summary>The table and index it reads, e.g. "OrderLine.PK_OrderLine"; null for operators that read no object.</summary>
    public string? Object { get; init; }

    /// <summary>The cost of this operator and everything under it (the optimizer's units).</summary>
    public double SubtreeCost { get; init; }

    /// <summary>The cost of this operator alone: its subtree minus its inputs.</summary>
    public double OwnCost { get; internal set; }

    /// <summary><see cref="OwnCost"/> as a share (0–1) of the statement's cost.</summary>
    public double CostShare { get; internal set; }

    /// <summary>Rows the optimizer expected over all executions.</summary>
    public double EstimatedRows { get; init; }

    /// <summary>Rows that came out (actual plans only; summed over threads).</summary>
    public long? ActualRows { get; init; }

    public long? ActualExecutions { get; init; }
    public long? LogicalReads { get; init; }
    public string? ExecutionMode { get; init; }
    public bool Parallel { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public List<PlanOperator> Children { get; } = new();

    /// <summary>The rows shown on the arrow out of it: actual when known, else estimated.</summary>
    public double Rows => ActualRows ?? EstimatedRows;

    /// <summary>How far off the estimate was (≥ 1, either direction); null without actual rows or with too few rows to matter.</summary>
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

/// <summary>An index SQL Server would have liked, from the plan's MissingIndexes.</summary>
public sealed record MissingIndex(double Impact, string Database, string Schema, string Table,
    IReadOnlyList<string> Equality, IReadOnlyList<string> Inequality, IReadOnlyList<string> Include)
{
    public string TableName => $"{Schema}.{Table}";

    /// <summary>"dbo.OrderLine (OrderID) INCLUDE (Amount)".</summary>
    public string Describe() =>
        $"{Unbracket(Schema)}.{Unbracket(Table)} ({string.Join(", ", Equality.Concat(Inequality).Select(Unbracket))})" +
        (Include.Count > 0 ? $" INCLUDE ({string.Join(", ", Include.Select(Unbracket))})" : "");

    /// <summary>A CREATE INDEX for it: equality columns first, then inequality, the rest included.</summary>
    public string CreateStatement()
    {
        var keys = Equality.Concat(Inequality).ToList();
        var name = "IX_" + Unbracket(Table) + "_" + string.Join("_", keys.Select(Unbracket));
        if (name.Length > 120) name = name[..120];
        return $"CREATE NONCLUSTERED INDEX [{name}]\nON {Database}.{Schema}.{Table} ({string.Join(", ", keys)})" +
               (Include.Count > 0 ? $"\nINCLUDE ({string.Join(", ", Include)})" : "") + ";";
    }

    private static string Unbracket(string name) => name.StartsWith('[') && name.EndsWith(']') ? name[1..^1].Replace("]]", "]") : name;
}

public enum FindingKind { Cost, Estimate, Warning, Lookup }

/// <summary>Something in a plan worth a look, pointing at the operator it's about.</summary>
public sealed record PlanFinding(FindingKind Kind, string Text, PlanOperator? Operator, bool Serious);

/// <summary>One statement's plan.</summary>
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

    /// <summary>The whole ShowPlanXML document it came from (what a .sqlplan file holds).</summary>
    public required string DocumentXml { get; init; }

    public IReadOnlyList<PlanFinding> Findings => _findings ??= PlanFindings.For(this);
    private IReadOnlyList<PlanFinding>? _findings;
}
