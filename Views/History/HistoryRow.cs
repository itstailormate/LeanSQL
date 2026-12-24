using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using LeanSQL.Services.History;

namespace LeanSQL.Views.History;

/// <summary>A run as the table of the history window shows it. While the run is in progress, <see cref="Tick"/> updates its duration.</summary>
public sealed class HistoryRow(RunRecord run, DateTime now) : INotifyPropertyChanged
{
    private const int QueryPreview = 300; // more does not fit in the column

    public RunRecord Run { get; } = run;
    public string Started { get; } = StartText(run.Started, now);
    public string Tab => Run.Tab;
    public string Place => $"{Run.Server} · {Run.Database}";
    public bool HasSql => Run.Sql != null;
    public bool IsRunning => Run.Outcome == RunOutcome.Running;

    public string Query { get; } =
        run.Sql is { } sql ? OneLine(sql)
        : run.Secret != null ? "🔒 SQL not kept: contains a password"
        : $"SQL not kept: longer than {RunRecord.MaxSqlLength:N0} characters";

    public string Result => Run.Outcome switch
    {
        RunOutcome.Completed => "Completed",
        RunOutcome.Failed => "Error",
        RunOutcome.Running => "Running",
        _ => "Cancelled"
    };

    public string Rows => Run.Rows?.ToString("N0", CultureInfo.CurrentCulture) ?? (IsRunning ? "…" : "–");
    public string Duration { get; private set; } = DurationText(run.Outcome == RunOutcome.Running ? now - run.Started : run.Elapsed);

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Tick(DateTime at)
    {
        if (!IsRunning) return;
        Duration = DurationText(at - Run.Started);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Duration)));
    }

    internal static string OneLine(string sql) =>
        Regex.Replace(sql.Length > QueryPreview ? sql[..QueryPreview] : sql, @"\s+", " ").Trim();

    internal static string StartText(DateTime started, DateTime now) => started.ToString(
        started.Date == now.Date ? "'Today' HH:mm:ss" : started.Year == now.Year ? "MMM d HH:mm:ss" : "yyyy MMM d HH:mm:ss",
        CultureInfo.InvariantCulture);

    internal static string DurationText(TimeSpan elapsed) =>
        elapsed.TotalMinutes < 1 ? elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
        : elapsed.TotalHours < 1 ? elapsed.ToString(@"m\:ss") + " min"
        : $"{(int)elapsed.TotalHours}:{elapsed:mm\\:ss} h";
}
