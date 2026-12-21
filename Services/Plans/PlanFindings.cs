namespace LeanSQL.Services.Plans;

/// <summary>The "worth a look" list: the few things in a plan that usually explain a slow query.</summary>
public static class PlanFindings
{
    public static List<PlanFinding> For(PlanStatement statement)
    {
        var list = new List<PlanFinding>();
        if (statement.Root is not { } root) return list;
        var ops = root.SelfAndDescendants().ToList();

        foreach (var op in ops.Where(o => o.CostShare >= 0.4).OrderByDescending(o => o.CostShare))
            list.Add(new PlanFinding(FindingKind.Cost,
                $"{PlanFormat.Pct(op.CostShare)} of the cost is {Describe(op)}{(op.Rows >= 1000 ? $" ({PlanFormat.Rows(op.Rows)} rows)" : "")}.", op, true));

        foreach (var op in ops.Where(o => o.Misestimate >= 10).OrderByDescending(o => o.Misestimate).Take(3))
            list.Add(new PlanFinding(FindingKind.Estimate,
                $"Row estimate off by ×{PlanFormat.Number(op.Misestimate ?? 0)} at {Describe(op)} (expected {PlanFormat.Rows(op.EstimatedRows)}, got {PlanFormat.Rows(op.ActualRows ?? 0)}): statistics may be stale.", op, false));

        foreach (var op in ops)
            foreach (var warning in op.Warnings)
                list.Add(new PlanFinding(FindingKind.Warning, $"{Capital(warning)} at {Describe(op)}.", op, false));
        foreach (var warning in statement.Warnings)
            list.Add(new PlanFinding(FindingKind.Warning, Capital(warning) + ".", null, false));

        foreach (var op in ops.Where(o => o.Physical is "Key Lookup" or "RID Lookup" && (o.ActualExecutions ?? 0) >= 1000))
            list.Add(new PlanFinding(FindingKind.Lookup,
                $"{op.Physical} runs {PlanFormat.Number(op.ActualExecutions ?? 0)} times on {op.Object}: an index that includes the columns would avoid it.", op, false));

        return list;
    }

    private static string Describe(PlanOperator op) =>
        op.Object != null ? $"{op.Physical} of {op.Object}" : op.Physical;

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
