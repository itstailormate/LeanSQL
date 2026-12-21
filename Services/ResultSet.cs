using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;

namespace LeanSQL.Services;

/// <summary>
/// One result set, filled by the query thread while the grid shows it.
///
/// Rows flow like this: the query thread calls <see cref="Add"/>; the first rows (up to the
/// limit in Settings) wait in a hand-off queue until the UI moves them into <see cref="Rows"/>
/// with <see cref="Publish"/>; rows past the limit go straight to a temp file. Cell values
/// longer than <see cref="PreviewChars"/> are kept whole in a second temp file and shown
/// shortened in the grid. <see cref="FullRow"/> and <see cref="AllRows"/> always return
/// complete values, so copies and exports are never cut short.
/// </summary>
public sealed class ResultSet : IDisposable
{
    /// <summary>Longer values are shortened in the grid only.</summary>
    public const int PreviewChars = 1_000;

    private readonly ConcurrentQueue<string?[]> _incoming = new();
    private readonly Dictionary<long, long> _longValues = new();   // row * columns + column → offset in _longStore
    private readonly HashSet<int> _rowsWithLongValues = new();      // guarded by _longValues
    private TempStore? _overflow;
    private TempStore? _longStore;
    private int _keptRows;
    private long _totalRows;
    private volatile bool _complete;
    private volatile bool _disposed;

    public required string[] Columns { get; init; }

    /// <summary>Rows shown in the grid. UI thread only.</summary>
    public ObservableCollection<string?[]> Rows { get; } = new();

    /// <summary>All rows received so far (in memory and on disk).</summary>
    public long TotalRows => Interlocked.Read(ref _totalRows);

    /// <summary>Rows that are (or will be) in <see cref="Rows"/>.</summary>
    public int KeptRows => Volatile.Read(ref _keptRows);

    public bool Truncated => TotalRows > KeptRows;

    /// <summary>The server has sent the last row (or the query stopped).</summary>
    public bool IsComplete => _complete;

    /// <summary>Rows past the in-memory limit could not be written to disk, so exports miss them.</summary>
    public bool OverflowFailed { get; private set; }

    // ───────────────────────────── query thread ─────────────────────────────

    internal void Add(string?[] row, int keepInMemory)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ResultSet)); // the tab was closed mid-query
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
            return value; // no disk space: keep it whole in memory rather than lose part of it
        }
    }

    private void Spill(string?[] row)
    {
        if (OverflowFailed) return;
        try
        {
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

    /// <summary>Moves up to <paramref name="max"/> waiting rows into <see cref="Rows"/>; returns how many moved.</summary>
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

    /// <summary>Row <paramref name="index"/> of <see cref="Rows"/> with every value at full length.</summary>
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

    /// <summary>One value of row <paramref name="index"/> of <see cref="Rows"/> at full length (reads only that value from disk).</summary>
    public string? FullValue(int index, int column)
    {
        long offset;
        lock (_longValues)
        {
            if (!_longValues.TryGetValue((long)index * Columns.Length + column, out offset)) return Rows[index][column];
        }
        return _longStore!.Read(offset, r => r.ReadString());
    }

    /// <summary>A grid value that is only the start of a longer one (the full value is on disk).</summary>
    public static bool IsPreview(string? value) => value is { Length: PreviewChars + 1 } && value[^1] == '…';

    /// <summary>Every row at full length: the grid's rows, then the ones past the limit. Use once complete.</summary>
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
/// Shares identical cell values within a column, so a value repeated on every row
/// (a status, a department, a date) is stored once. Columns where most values are
/// unique (IDs, timestamps) stop pooling after <see cref="MaxEntries"/> distinct values.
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
            _values = null; // mostly unique: pooling would only cost memory
            return value;
        }
        _values.Add(value, value);
        return value;
    }
}
