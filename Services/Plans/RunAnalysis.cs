namespace LeanSQL.Services.Plans;

/// <summary>
/// The findings of a Performance Analyzer run. The app reads them on the thread of the run (plans can be megabytes). They are the plans,
/// the STATISTICS IO / TIME (Detailed runs), and the client statistics (Analyzer and Detailed runs).
/// </summary>
public sealed record RunAnalysis(IReadOnlyList<PlanStatement> Plans, IoStatistics? Io, ClientStatistics? Statistics);
