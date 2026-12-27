using System.Globalization;

namespace LeanSQL.Services.Plans;

/// <summary>Short numbers and times, in the number format of Windows: 18,204 · 1.6 M · 2.1 bn · 0:01.2.</summary>
public static class PlanFormat
{
    public static string Rows(double rows) => rows switch
    {
        >= 1e9 => (rows / 1e9).ToString("0.#") + " bn",
        >= 1e6 => (rows / 1e6).ToString("0.#") + " M",
        >= 1e5 => (rows / 1e3).ToString("0") + " k",
        _ => rows.ToString("#,0")
    };

    public static string Bytes(double bytes) => bytes switch
    {
        >= 1073741824d => (bytes / 1073741824d).ToString("0.##") + " GB",
        >= 1048576d => (bytes / 1048576d).ToString("0.##") + " MB",
        >= 1024d => (bytes / 1024d).ToString("0.#") + " KB",
        _ => bytes.ToString("#,0") + " B"
    };

    public static string Number(double n) => n.ToString("#,0");

    /// <summary>A 0–1 part as "58%".</summary>
    public static string Pct(double share) => (share * 100).ToString("0") + "%";

    public static string Ms(long ms) => ms >= 1000 ? (ms / 1000.0).ToString("0.0") + " s" : ms.ToString("#,0") + " ms";

    /// <summary>The cost of a plan or of an operator.</summary>
    public static string Cost(double cost) => cost.ToString("0.###");

    /// <summary>The time of a run: 0:01.2, and 1:05:00 from one hour.</summary>
    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{t:m\\:ss}{Decimals}{t:%f}";

    /// <summary>The exact time of a run: 00:00:01.200.</summary>
    public static string Clock(TimeSpan t) => $"{(int)t.TotalHours:00}:{t:mm\\:ss}{Decimals}{t:fff}";

    // The format of a TimeSpan cannot take the decimal character from Windows.
    private static string Decimals => NumberFormatInfo.CurrentInfo.NumberDecimalSeparator;
}
