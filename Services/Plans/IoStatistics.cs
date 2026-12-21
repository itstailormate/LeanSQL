using System.Globalization;
using System.Text.RegularExpressions;

namespace LeanSQL.Services.Plans;

/// <summary>Reads per table, summed over the run's statements (from SET STATISTICS IO).</summary>
public sealed record TableReads(string Table, long Scans, long LogicalReads, long PhysicalReads, long ReadAheadReads, long LobLogicalReads);

/// <summary>What SET STATISTICS IO and TIME reported for a run, read from its messages.</summary>
public sealed partial record IoStatistics(IReadOnlyList<TableReads> Tables, long CpuMs, long ElapsedMs, long CompileCpuMs, long CompileElapsedMs)
{
    public bool IsEmpty => Tables.Count == 0 && CpuMs == 0 && ElapsedMs == 0 && CompileCpuMs == 0 && CompileElapsedMs == 0;

    /// <summary>
    /// Sums the "Table 'X'. Scan count …, logical reads …" and "CPU time = … ms, elapsed time = … ms" messages.
    /// Worktables and workfiles (tempdb helpers) are kept: a large one is itself worth seeing.
    /// </summary>
    public static IoStatistics Parse(IEnumerable<string> messages)
    {
        var tables = new Dictionary<string, TableReads>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        long cpu = 0, elapsed = 0, compileCpu = 0, compileElapsed = 0;

        foreach (var message in messages)
        {
            foreach (Match m in TableLine().Matches(message))
            {
                var name = m.Groups["table"].Value;
                var row = new TableReads(name, N(m, "scans"), N(m, "logical"), N(m, "physical"), N(m, "ahead"), N(m, "lob"));
                if (tables.TryGetValue(name, out var had))
                    row = new TableReads(name, had.Scans + row.Scans, had.LogicalReads + row.LogicalReads,
                        had.PhysicalReads + row.PhysicalReads, had.ReadAheadReads + row.ReadAheadReads, had.LobLogicalReads + row.LobLogicalReads);
                else order.Add(name);
                tables[name] = row;
            }

            var compile = message.Contains("parse and compile", StringComparison.OrdinalIgnoreCase);
            foreach (Match m in TimeLine().Matches(message))
            {
                if (compile) { compileCpu += N(m, "cpu"); compileElapsed += N(m, "elapsed"); }
                else { cpu += N(m, "cpu"); elapsed += N(m, "elapsed"); }
            }
        }

        var list = order.Select(t => tables[t]).OrderByDescending(t => t.LogicalReads + t.LobLogicalReads).ToList();
        return new IoStatistics(list, cpu, elapsed, compileCpu, compileElapsed);
    }

    private static long N(Match m, string group) =>
        m.Groups[group].Success && long.TryParse(m.Groups[group].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    [GeneratedRegex(@"Table '(?<table>[^']+)'\. Scan count (?<scans>\d+), logical reads (?<logical>\d+), physical reads (?<physical>\d+)(?:.*?read-ahead reads (?<ahead>\d+))?(?:.*?lob logical reads (?<lob>\d+))?", RegexOptions.IgnoreCase)]
    private static partial Regex TableLine();

    [GeneratedRegex(@"CPU time = (?<cpu>\d+) ms,\s*elapsed time = (?<elapsed>\d+) ms", RegexOptions.IgnoreCase)]
    private static partial Regex TimeLine();
}
