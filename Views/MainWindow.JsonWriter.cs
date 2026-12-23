using System.Windows;
using LeanSQL.Builder.Import;
using LeanSQL.Builder.JsonWriter;
using LeanSQL.Services;
using LeanSQL.Views.Json;

namespace LeanSQL.Views;

/// <summary>
/// The windows of the JSON writer: one for each request from a JSON viewer. The main window does not own them. They
/// close when their server disconnects and when the main window closes.
/// </summary>
public partial class MainWindow
{
    /// <summary>OPENJSON needs compatibility level 130 (SQL Server 2016) or higher.</summary>
    private const int OpenJsonLevel = 130;

    private readonly List<JsonWriterWindow> _writers = new();
    private bool _writersEnded; // the main window closes: do not open more writers, because an open window keeps the app alive

    /// <summary>The JSON viewer of these results can open the writer.</summary>
    private void ListenForJsonQuery(ResultsPanel results, ServerSession session) =>
        results.JsonQueryRequested += (_, request) => Surface(OpenJsonWriterAsync(session, request));

    private async Task OpenJsonWriterAsync(ServerSession session, JsonWriteRequest request)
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

        if (request.Target.UsesOpenJson && await LevelOf(session, origin.Database) is { } level && level < OpenJsonLevel)
        {
            CannotWrite($"OPENJSON needs compatibility level {OpenJsonLevel} (SQL Server 2016) or higher. {origin.Database} is at {level}.");
            return;
        }

        var query = await Task.Run(() => request.Target.CreateQuery(source, request.JsonColumn, request.Texts));
        if (_writersEnded || !_sessions.Contains(session)) return; // the app closed, or the server disconnected, during the read

        var window = new JsonWriterWindow(session, origin.Database, source.Columns[request.JsonColumn], query);
        _writers.Add(window);
        window.Closed += (_, _) => _writers.Remove(window);
        window.QueryRequested += (_, sql) =>
        {
            OpenTab(session, origin.Database, sql);
            Activate();
        };
        window.VisualQueryRequested += (_, sql) => Surface(OpenInVisualQueryAsync(window, origin.Database, sql));
        ListenForJsonQuery(window.Results, session); // the preview can hold JSON too
        window.Show();
    }

    /// <summary>The compatibility level. Null if it is not readable: then the preview tells if OPENJSON does not work.</summary>
    private static async Task<int?> LevelOf(ServerSession session, string database)
    {
        try { return await Metadata.GetCompatibilityLevelAsync(session, database); }
        catch (Exception) { return null; }
    }

    /// <summary>Opens the SQL of a writer in Visual Query. The writer closes, but only if Visual Query can open the SQL.</summary>
    private async Task OpenInVisualQueryAsync(JsonWriterWindow writer, string database, string sql)
    {
        writer.IsEnabled = false; // no second click during the read
        ImportResult? result;
        try { result = await ImportForBuilderAsync(writer, writer.Session, database, () => new ScriptQuery(sql)); }
        finally { writer.IsEnabled = true; }

        // The user can close the app or disconnect the server during the read.
        if (result == null || _writersEnded || !_sessions.Contains(writer.Session)) return;
        writer.Close();
        Activate();
        ShowInBuilder(writer.Session, result);
    }

    private void CannotWrite(string reason) => ThemedDialog.Notify(this, DialogKind.Info, "Can't write a query for this result", reason);

    /// <summary>Closes the writers of one server (Disconnect), or all of them (when the main window closes).</summary>
    private void CloseJsonWriters(ServerSession? session = null)
    {
        _writersEnded |= session == null;
        foreach (var window in _writers.Where(w => session == null || ReferenceEquals(w.Session, session)).ToList()) window.Close();
    }
}
