using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace LeanSQL.Services.History;

/// <summary>
/// The last runs, newest first, in one encrypted file (%APPDATA%\LeanSQL\history.dat). Windows encrypts it for the current Windows account,
/// the same as it encrypts saved passwords. There is no copy in memory: each action reads the file. Thus, two windows of LeanSQL
/// use the same history. Only the runs that did not end are in memory. A failure never disturbs a run.
/// </summary>
/// <param name="read">The content of the file. Null if there is no file.</param>
public sealed class RunHistory(Func<byte[]?> read, Action<byte[]> write)
{
    public const int MaxRuns = 10;
    private const string FileName = "history.dat";

    public static RunHistory Current { get; } = new(() => AppData.ReadBytes(FileName), bytes => AppData.WriteBytes(FileName, bytes));

    private readonly List<RunRecord> _running = new(); // newest first
    private string? _saveProblem;

    /// <summary>A run started or ended, or its save failed.</summary>
    public event EventHandler? Changed;

    /// <summary>The runs in progress and the saved runs, and the reason if a run is missing because the app could not use the file.</summary>
    public (IReadOnlyList<RunRecord> Runs, string? Problem) Read()
    {
        try
        {
            return (_running.Concat(Load()).ToList(), _saveProblem);
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            return (_running.ToList(), $"Couldn't read the history: {ex.Message}");
        }
    }

    /// <summary>The run is in progress. The file gets it when it ends.</summary>
    public void Start(RunRecord run)
    {
        _running.Insert(0, run);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Saves a run that ended.</summary>
    public void End(RunRecord run)
    {
        _running.RemoveAll(run.IsSameRun);
        try
        {
            write(Encrypt(Load().Prepend(run).Take(MaxRuns).ToList())); // if the read fails, do not write: the old runs stay safe
            _saveProblem = null;
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            _saveProblem = $"The last run wasn't saved: {ex.Message}";
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsFileProblem(Exception ex) => ex is IOException or UnauthorizedAccessException or CryptographicException;

    /// <summary>A file that is damaged, or from a different Windows account, is not readable again. Then the history starts empty.</summary>
    private IReadOnlyList<RunRecord> Load()
    {
        if (read() is not { } bytes) return Array.Empty<RunRecord>();
        try
        {
            return Decrypt(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return Array.Empty<RunRecord>();
        }
    }

    internal static byte[] Encrypt(IReadOnlyList<RunRecord> runs) =>
        ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(runs), null, DataProtectionScope.CurrentUser);

    internal static IReadOnlyList<RunRecord> Decrypt(byte[] bytes) =>
        JsonSerializer.Deserialize<List<RunRecord>>(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser)) ?? new();
}
