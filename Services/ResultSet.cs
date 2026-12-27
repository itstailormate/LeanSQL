using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;

namespace LeanSQL.Services;

/// <summary>Where a result came from: the text of its batch, its number (from 0) in the results of that batch, and the database.</summary>
public sealed record ResultSource(string Batch, int Index, string Database)
{
    /// <summary>
    /// The number of results of the full batch, also those after an error and those that do not show. 0 (not known) until the batch
    /// ends, and if a cancel or a severe error stopped it.
    /// </summary>
    public int Total { get; set; }
}

/// <summary>
/// One result set. The query thread fills it while the grid shows it.
///
/// The rows move as follows. The query thread calls <see cref="Add"/>. The first rows (to the
/// limit in Settings) wait in a hand-off queue. Then the UI moves them into <see cref="Rows"/>
/// with <see cref="Publish"/>. The rows after the limit go directly to a temp file. If a cell value is
/// longer than <see cref="PreviewChars"/>, a second temp file keeps the full value, and the grid shows
/// a shorter value. <see cref="FullRow"/> and <see cref="AllRows"/> always return
/// full values. Thus, copies and exports always contain the full values.
/// </summary>
public sealed class ResultSet : IDisposable
{
    /// <summary>Only the grid shows longer values in a shorter form.</summary>
    public const int PreviewChars = 1_000;

    private readonly ConcurrentQueue<string?[]> _incoming = new();
    private readonly Dictionary<long, long> _longValues = new();   // row * columns + column → offset in _longStore
    private readonly HashSet<int> _rowsWithLongValues = new();      // _longValues is the lock for this
    private TempStore? _overflow;
    private TempStore? _longStore;
    private int _keptRows;
    private long _totalRows;
    private volatile bool _complete;
    private volatile bool _disposed;

    /// <summary>The name that the grid shows for a column without a name.</summary>
    public const string NoColumnName = "(No column name)";

    public required string[] Columns { get; init; }

    /// <summary>The query that gave this result. Null if it is not known.</summary>
    public ResultSource? Source { get; init; }

    /// <summary>The rows that the grid shows. Use only on the UI thread.</summary>
    public ObservableCollection<string?[]> Rows { get; } = new();

    /// <summary>All rows received until now (in memory and on disk).</summary>
    public long TotalRows => Interlocked.Read(ref _totalRows);

    /// <summary>The rows that are in <see cref="Rows"/> now or will be in it later.</summary>
    public int KeptRows => Volatile.Read(ref _keptRows);

    public bool Truncated => TotalRows > KeptRows;

    /// <summary>The server sent the last row (or the query stopped).</summary>
    public bool IsComplete => _complete;

    /// <summary>The disk is full or almost full: rows after the memory limit are not on it. Thus, exports do not have them.</summary>
    public bool OverflowFailed { get; private set; }

    /// <summary>An error or a cancel stopped the result, so that rows can be missing. Known when <see cref="IsComplete"/> is true.</summary>
    public bool Partial { get; private set; }

    /// <summary>The last row is in <see cref="Rows"/>. A fast query can be complete while its rows still wait. Use only on the UI thread.</summary>
    public bool AllRowsShown => IsComplete && Rows.Count >= KeptRows;

    // ───────────────────────────── query thread ─────────────────────────────

    internal void Add(string?[] row, int keepInMemory)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ResultSet)); // the user closed the tab during the query
        if (KeptRows < keepInMemory)
        {
            var index = KeptRows;
            for (var c = 0; c < row.Length; c++)
                if (row[c] is { Length: > PreviewChars } value)
                    row[c] = StoreLongValue(index, c, value);
            _incoming.Enqueue(row);
            Volatile.Write(ref _keptRows, index + 1);
        }
        else
        {
            Spill(row);
        }
        Interlocked.Increment(ref _totalRows);
    }

    internal void Complete() => _complete = true;

    /// <summary>Before <see cref="Complete"/>, because the UI reads it after that.</summary>
    internal void MarkPartial() => Partial = true;

    private string StoreLongValue(int row, int column, string value)
    {
        try
        {
            _longStore ??= new TempStore();
            var offset = _longStore.Append(w => w.Write(value));
            lock (_longValues)
            {
                _longValues[(long)row * Columns.Length + column] = offset;
                _rowsWithLongValues.Add(row);
            }
            return value[..PreviewChars] + "…";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return value; // no disk space: keep the full value in memory, so that no part of it is lost
        }
    }

    internal SpaceCheck Space { get; init; } = new(TempStore.FreeSpace);

    private void Spill(string?[] row)
    {
        if (OverflowFailed) return;
        try
        {
            if (_overflow != null && Space.IsLow(_overflow.Length))
            {
                OverflowFailed = true;
                return;
            }
            _overflow ??= new TempStore();
            _overflow.Append(w =>
            {
                foreach (var value in row)
                {
                    w.Write(value != null);
                    if (value != null) w.Write(value);
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            OverflowFailed = true;
        }
    }

    // ───────────────────────────── UI thread ─────────────────────────────

    /// <summary>
    /// Moves a maximum of <paramref name="max"/> waiting rows into <see cref="Rows"/>. Returns the number of rows that
    /// moved.
    /// </summary>
    public int Publish(int max)
    {
        var moved = 0;
        while (moved < max && _incoming.TryDequeue(out var row))
        {
            Rows.Add(row);
            moved++;
        }
        return moved;
    }

    /// <summary>Row <paramref name="index"/> of <see cref="Rows"/>, with all values at full length.</summary>
    public string?[] FullRow(int index)
    {
        var row = Rows[index];
        List<(int Column, long Offset)> longOnes;
        lock (_longValues)
        {
            if (!_rowsWithLongValues.Contains(index)) return row;
            longOnes = new List<(int, long)>();
            for (var c = 0; c < Columns.Length; c++)
                if (_longValues.TryGetValue((long)index * Columns.Length + c, out var offset))
                    longOnes.Add((c, offset));
        }

        var full = (string?[])row.Clone();
        foreach (var (column, offset) in longOnes)
            full[column] = _longStore!.Read(offset, r => r.ReadString());
        return full;
    }

    /// <summary>
    /// One value of row <paramref name="index"/> of <see cref="Rows"/> at full length. It reads only that value from
    /// the disk.
    /// </summary>
    public string? FullValue(int index, int column)
    {
        long offset;
        lock (_longValues)
        {
            if (!_longValues.TryGetValue((long)index * Columns.Length + column, out offset)) return Rows[index][column];
        }
        return _longStore!.Read(offset, r => r.ReadString());
    }

    /// <summary>A grid value that is only the start of a longer value. The full value is on the disk.</summary>
    public static bool IsPreview(string? value) => value is { Length: PreviewChars + 1 } && value[^1] == '…';

    /// <summary>
    /// All rows at full length: the rows of the grid, then the rows after the limit. Use this only when the result set
    /// is complete.
    /// </summary>
    public IEnumerable<string?[]> AllRows()
    {
        for (var i = 0; i < Rows.Count; i++) yield return FullRow(i);
        if (_overflow == null) yield break;

        foreach (var row in _overflow.ReadAll(r =>
                 {
                     var values = new string?[Columns.Length];
                     for (var c = 0; c < values.Length; c++)
                         values[c] = r.ReadBoolean() ? r.ReadString() : null;
                     return values;
                 }))
            yield return row;
    }

    public void Dispose()
    {
        _disposed = true;
        _overflow?.Dispose();
        _longStore?.Dispose();
        _overflow = _longStore = null;
    }
}

/// <summary>
/// Shares cell values that are the same in a column. Thus, a value that occurs on each row
/// (a status, a department, a date) is stored one time. If most values of a column are
/// unique (IDs, timestamps), the pool stops after <see cref="MaxEntries"/> different values.
/// </summary>
internal sealed class StringPool
{
    private const int MaxEntries = 20_000;
    private const int MaxLength = 128;

    private Dictionary<string, string>? _values = new(StringComparer.Ordinal);

    public string? Share(string? value)
    {
        if (value == null || _values == null || value.Length > MaxLength) return value;
        if (_values.TryGetValue(value, out var shared)) return shared;
        if (_values.Count >= MaxEntries)
        {
            _values = null; // most values are unique: a pool only uses more memory
            return value;
        }
        _values.Add(value, value);
        return value;
    }
}
