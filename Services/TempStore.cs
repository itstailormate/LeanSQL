using System.IO;
using System.Text;

namespace LeanSQL.Services;

/// <summary>
/// A scratch file in %TEMP%\LeanSQL. You can only add data to the end. Windows deletes the file when it closes
/// (FileOptions.DeleteOnClose), also if the app crashes. One thread can add data while
/// a different thread reads it.
/// </summary>
internal sealed class TempStore : IDisposable
{
    private readonly object _gate = new();
    private readonly Stream _file;
    private readonly BinaryWriter _writer;
    private readonly BinaryReader _reader;
    private bool _atEnd = true; // do not seek on appends that follow each other, because a seek flushes the write buffer

    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "LeanSQL");

    /// <summary>Deletes the files that a crash of Windows left. A file that an open result uses is locked, and stays.</summary>
    public static void DeleteLeftovers() => DeleteLeftovers(Folder);

    internal static void DeleteLeftovers(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder, "*.tmp"))
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* in use */ }
        }
    }

    public TempStore() : this(NewFile()) { }

    /// <summary>For tests: a file that cannot be written.</summary>
    internal TempStore(Stream file)
    {
        _file = file;
        _writer = new BinaryWriter(_file, Encoding.UTF8, leaveOpen: true);
        _reader = new BinaryReader(_file, Encoding.UTF8, leaveOpen: true);
    }

    private static FileStream NewFile()
    {
        Directory.CreateDirectory(Folder);
        return new FileStream(Path.Combine(Folder, $"{Guid.NewGuid():N}.tmp"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
    }

    /// <summary>The size of the file in bytes.</summary>
    public long Length
    {
        get { lock (_gate) return _file.Length; }
    }

    /// <summary>The free bytes of the disk with the files. If Windows does not tell it (a network folder), the disk counts as empty.</summary>
    public static long FreeSpace()
    {
        try { return new DriveInfo(Path.GetFullPath(Folder)).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return long.MaxValue; }
    }

    /// <summary>Writes one record. Returns the start position of the record. If a write fails, no partial record stays.</summary>
    public long Append(Action<BinaryWriter> write)
    {
        lock (_gate)
        {
            if (!_atEnd) _file.Seek(0, SeekOrigin.End);
            _atEnd = true;
            var start = _file.Position;
            try
            {
                write(_writer);
            }
            catch
            {
                try { _file.SetLength(start); } catch (IOException) { /* the file is not usable, also if this call is successful */ }
                throw;
            }
            return start;
        }
    }

    public T Read<T>(long offset, Func<BinaryReader, T> read)
    {
        lock (_gate)
        {
            _atEnd = false;
            _file.Position = offset;
            return read(_reader);
        }
    }

    /// <summary>All records in the sequence of the writes. The result also includes appends made during the iteration.</summary>
    public IEnumerable<T> ReadAll<T>(Func<BinaryReader, T> read)
    {
        long position = 0;
        while (true)
        {
            T item;
            lock (_gate)
            {
                _atEnd = false;
                if (position >= _file.Length) yield break;
                _file.Position = position;
                item = read(_reader);
                position = _file.Position;
            }
            yield return item;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            // On a full disk, the last write fails, but the file is closed and gone. The tab must close too.
            try { _file.Dispose(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nobody reads the rows again */ }
        }
    }
}

/// <summary>
/// Stops a result before it fills the disk, because Windows and the other programs also need space. It looks at the disk only from time to
/// time, thus a small result needs no free space.
/// </summary>
/// <param name="every">The number of bytes between two looks.</param>
internal sealed class SpaceCheck(Func<long> freeBytes, long every = 64L << 20)
{
    /// <summary>2 GB.</summary>
    public const long Minimum = 2L << 30;

    private long _looked;

    /// <param name="written">The size of the file of the result.</param>
    public bool IsLow(long written)
    {
        if (written - _looked < every) return false;
        _looked = written;
        return freeBytes() < Minimum;
    }
}
