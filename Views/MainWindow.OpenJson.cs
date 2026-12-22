using System.Windows;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.OpenJson;
using LeanSQL.Services;
using LeanSQL.Views.Json;

namespace LeanSQL.Views;

/// <summary>
/// The windows of the OPENJSON writer: one for each request from a JSON viewer. The main window does not own them. They
/// close when their server disconnects and when the main window closes.
/// </summary>
public partial class MainWindow
{
    /// <summary>OPENJSON needs compatibility level 130 (SQL Server 2016) or higher.</summary>
    private const int OpenJsonLevel = 130;

    private readonly List<OpenJsonWindow> _openJson = new();
    private bool _openJsonEnded; // the main window closes: do not open more writers, because an open window keeps the app alive

    /// <summary>The JSON viewer of these results can open the writer.</summary>
    private void ListenForOpenJson(ResultsPanel results, ServerSession session) =>
        results.OpenJsonRequested += (_, request) => Surface(OpenJsonWriterAsync(session, request));

    private async Task OpenJsonWriterAsync(ServerSession session, OpenJsonRequest request)
    {
        if (request.Source is not { } origin)
        {
            CannotWrite("LeanSQL doesn't know which query gave this result. Run it again, then try once more.");
            return;
        }

        SourceQuery source;
        try
        {
            source = SourceQuery.For(origin.Batch, origin.Index, request.Columns, origin.Total);
        }
        catch (ImportException ex)
        {
            CannotWrite(ex.Message);
            return;
        }

        int? level = null;
        try { level = await Metadata.GetCompatibilityLevelAsync(session, origin.Database); }
        catch (Exception) { /* not readable: the preview tells if OPENJSON does not work */ }
        if (level < OpenJsonLevel)
        {
            CannotWrite($"OPENJSON needs compatibility level {OpenJsonLevel} (SQL Server 2016) or higher. {origin.Database} is at {level}.");
            return;
        }

        var query = await Task.Run(() =>
            OpenJsonQuery.Create(source, request.JsonColumn, ArrayKeys.Read(request.Texts, request.Levels), request.Picked));
        if (_openJsonEnded || !_sessions.Contains(session)) return; // the app closed, or the server disconnected, during the read

        var window = new OpenJsonWindow(session, origin.Database, source.Columns[request.JsonColumn], query);
        _openJson.Add(window);
        window.Closed += (_, _) => _openJson.Remove(window);
        window.QueryRequested += (_, sql) =>
        {
            OpenTab(session, origin.Database, sql);
            Activate();
        };
        window.VisualQueryRequested += (_, sql) => Surface(OpenInVisualQueryAsync(window, origin.Database, sql));
        ListenForOpenJson(window.Results, session); // the preview can hold JSON too
        window.Show();
    }

    /// <summary>Opens the SQL of a writer in Visual Query. The writer closes, but only if Visual Query can open the SQL.</summary>
    private async Task OpenInVisualQueryAsync(OpenJsonWindow writer, string database, string sql)
    {
        writer.IsEnabled = false; // no second click during the read
        ImportResult? result;
        try { result = await ImportForBuilderAsync(writer, writer.Session, database, () => sql); }
        finally { writer.IsEnabled = true; }

        // The user can close the app or disconnect the server during the read.
        if (result == null || _openJsonEnded || !_sessions.Contains(writer.Session)) return;
        writer.Close();
        Activate();
        ShowInBuilder(writer.Session, result);
    }

    private void CannotWrite(string reason) => ThemedDialog.Notify(this, DialogKind.Info, "Can't write a query for this result", reason);

    /// <summary>Closes the writers of one server (Disconnect), or all of them (when the main window closes).</summary>
    private void CloseOpenJsonWindows(ServerSession? session = null)
    {
        _openJsonEnded |= session == null;
        foreach (var window in _openJson.Where(w => session == null || ReferenceEquals(w.Session, session)).ToList()) window.Close();
    }
}
