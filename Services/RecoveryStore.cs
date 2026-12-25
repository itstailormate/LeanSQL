using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using LeanSQL.Services.History;
using LeanSQL.Services.Organizer;

namespace LeanSQL.Services;

/// <summary>A query tab with changes that are not saved.</summary>
/// <param name="Number">The number of its automatic name ("Query 3").</param>
/// <param name="Name">The name that the user gave. Null if there is none.</param>
/// <param name="FileWritten">The write time of the file when the tab read or saved it. A later save can then find a change from outside.</param>
public sealed record UnsavedQuery(string Server, string User, string Database, int Number, string? Name, string? FilePath, DateTime? FileWritten, string Sql);

/// <summary>
/// A copy of the unsaved queries, for the time after a crash, a power cut or an end in Task Manager. Each LeanSQL that runs has its own
/// file (%APPDATA%\LeanSQL\recovery-process-start.dat). Windows encrypts it for the current Windows account, the same as the history. A
/// normal close deletes it. Thus, a file without its process is from a crash. If the history is off, there is no copy.
/// </summary>
/// <param name="started">The start time of the process. Windows uses the id of a process again, thus the id is not sufficient.</param>
/// <param name="isOn">Permission to write SQL to the disk.</param>
public sealed partial class RecoveryStore(string folder, int process, long started, Func<int, long, bool> isRunning, Func<bool> isOn)
{
    public static RecoveryStore Current { get; } = ForThisProcess();

    private readonly string _ownFile = $"recovery-{process}-{started}.dat";
    private Task _work = Task.CompletedTask;
    private Func<IReadOnlyList<UnsavedQuery>>? _next;          // only the newest state is important
    private IReadOnlyList<UnsavedQuery>? _saved = Array.Empty<UnsavedQuery>(); // the state of the file. Null: not known

    private static RecoveryStore ForThisProcess()
    {
        using var me = Process.GetCurrentProcess();
        return new RecoveryStore(AppData.Folder, me.Id, StartOf(me), IsRunning, () => App.Settings.KeepHistory);
    }

    // ───────────────────────────── the queries of this process ─────────────────────────────

    /// <summary>
    /// Writes the unsaved queries in the background, because the search for passwords and the encryption take time in a long script. A
    /// failure does not disturb the user; the next change tries again.
    /// </summary>
    /// <param name="queries">Runs in the background too.</param>
    public void Save(Func<IReadOnlyList<UnsavedQuery>> queries)
    {
        Volatile.Write(ref _next, queries);
        _work = _work.ContinueWith(_ => Write(), TaskScheduler.Default); // one after the other
    }

    /// <summary>Waits for the writes. Returns false if the last one failed. It never throws, because the app calls it when it closes.</summary>
    public bool Finish()
    {
        try { _work.Wait(); }
        catch (AggregateException) { _saved = null; }
        return _saved != null;
    }

    private void Write()
    {
        if (Interlocked.Exchange(ref _next, null) is not { } queries) return; // an earlier write already used the newest state
        try
        {
            var wanted = isOn() ? queries() : Array.Empty<UnsavedQuery>();
            if (_saved != null && wanted.SequenceEqual(_saved)) return;
            _saved = null;
            Replace(_ownFile, wanted.Where(MayKeep).ToList());
            _saved = wanted;
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            // _saved is null: the next change writes again.
        }
    }

    private static bool MayKeep(UnsavedQuery query) =>
        query.Sql.Length <= RunRecord.MaxSqlLength && !string.IsNullOrWhiteSpace(query.Sql) && SqlSecrets.Find(query.Sql) == null;

    /// <summary>A normal close: there is nothing to recover.</summary>
    public void Delete()
    {
        Save(Array.Empty<UnsavedQuery>);
        Finish();
    }

    // ───────────────────────────── the queries of a crash ─────────────────────────────

    /// <summary>The queries of this server and login that a crash left.</summary>
    public IReadOnlyList<UnsavedQuery> LeftOver(string server, string user) =>
        LeftOverFiles().SelectMany(f => f.Queries).Where(q => IsFrom(q, server, user)).ToList();

    public int LeftOverCount => LeftOverFiles().Sum(f => f.Queries.Count);

    /// <summary>The user answered: these queries leave their files. If this fails, the app asks again at the next connection.</summary>
    public void RemoveLeftOver(string server, string user)
    {
        foreach (var (file, queries) in LeftOverFiles())
        {
            var others = queries.Where(q => !IsFrom(q, server, user)).ToList();
            if (others.Count == queries.Count) continue;
            try { Replace(file, others); }
            catch (Exception ex) when (IsFileProblem(ex)) { /* asks again */ }
        }
    }

    /// <summary>Deletes all files, also those of a crash. The next change in a query writes a new one.</summary>
    /// <exception cref="IOException">A file is in use.</exception>
    public void DeleteAll()
    {
        Finish();
        _saved = null;
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder, "recovery-*")) File.Delete(file);
    }

    private static bool IsFrom(UnsavedQuery query, string server, string user) =>
        OrganizerRules.SameServer(query.Server, server) && query.User == user;

    private List<(string File, IReadOnlyList<UnsavedQuery> Queries)> LeftOverFiles()
    {
        var found = new List<(string, IReadOnlyList<UnsavedQuery>)>();
        if (!Directory.Exists(folder)) return found;
        foreach (var path in Directory.GetFiles(folder, "recovery-*.dat").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            if (FileName().Match(name) is not { Success: true } match || !int.TryParse(match.Groups[1].Value, out var id)
                || !long.TryParse(match.Groups[2].Value, out var start) || name == _ownFile || isRunning(id, start)) continue;
            try
            {
                found.Add((name, Decrypt(File.ReadAllBytes(path))));
            }
            catch (Exception ex) when (IsFileProblem(ex) || ex is JsonException)
            {
                // damaged, in use, or from a different Windows account
            }
        }
        return found;
    }

    // ───────────────────────────── files and processes ─────────────────────────────

    private void Replace(string file, IReadOnlyList<UnsavedQuery> queries)
    {
        if (queries.Count == 0) AppData.Delete(file, folder);
        else AppData.WriteBytes(file, Encrypt(queries), folder, toDisk: true);
    }

    private static byte[] Encrypt(IReadOnlyList<UnsavedQuery> queries) =>
        ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(queries), null, DataProtectionScope.CurrentUser);

    private static IReadOnlyList<UnsavedQuery> Decrypt(byte[] bytes) =>
        JsonSerializer.Deserialize<List<UnsavedQuery>>(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser)) ?? new();

    private static bool IsFileProblem(Exception ex) => ex is IOException or UnauthorizedAccessException or CryptographicException;

    internal static long StartOf(Process process) => process.StartTime.ToFileTimeUtc();

    internal static bool IsRunning(int id, long started)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            try
            {
                return StartOf(process) == started;
            }
            catch (Win32Exception) // no access, for example a LeanSQL that runs as administrator
            {
                using var me = Process.GetCurrentProcess();
                return process.ProcessName == me.ProcessName;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false; // it ended
        }
    }

    [GeneratedRegex(@"^recovery-([0-9]+)-([0-9]+)\.dat\z")]
    private static partial Regex FileName();
}
