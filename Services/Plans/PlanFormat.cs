using System.Globalization;

namespace LeanSQL.Services.Plans;

/// <summary>Short numbers for the plan view: 18,204 · 1.6 M · 41.2 M · 2.1 bn.</summary>
public static class PlanFormat
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Rows(double rows) => rows switch
    {
        >= 1e9 => (rows / 1e9).ToString("0.#", Invariant) + " bn",
        >= 1e6 => (rows / 1e6).ToString("0.#", Invariant) + " M",
        >= 1e5 => (rows / 1e3).ToString("0", Invariant) + " k",
        _ => rows.ToString("#,0", Invariant)
    };

    public static string Bytes(double bytes) => bytes switch
    {
        >= 1073741824d => (bytes / 1073741824d).ToString("0.##", Invariant) + " GB",
        >= 1048576d => (bytes / 1048576d).ToString("0.##", Invariant) + " MB",
        >= 1024d => (bytes / 1024d).ToString("0.#", Invariant) + " KB",
        _ => bytes.ToString("#,0", Invariant) + " B"
    };

    public static string Number(double n) => n.ToString("#,0", Invariant);

    /// <summary>A 0–1 share as "58%".</summary>
    public static string Pct(double share) => (share * 100).ToString("0", Invariant) + "%";

    public static string Ms(long ms) => ms >= 1000 ? (ms / 1000.0).ToString("0.0", Invariant) + " s" : ms.ToString("#,0", Invariant) + " ms";

    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss\.f");
}
