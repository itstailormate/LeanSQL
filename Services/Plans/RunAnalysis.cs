namespace LeanSQL.Services.Plans;

/// <summary>
/// What a Performance Analyzer run found, read on the run's thread (plans can be megabytes): its plans,
/// its STATISTICS IO / TIME (Detailed runs), and its client statistics (Analyzer and Detailed runs).
/// </summary>
public sealed record RunAnalysis(IReadOnlyList<PlanStatement> Plans, IoStatistics? Io, ClientStatistics? Statistics);
