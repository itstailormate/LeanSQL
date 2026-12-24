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
    private readonly FileStream _file;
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

    public TempStore()
    {
        Directory.CreateDirectory(Folder);
        _file = new FileStream(Path.Combine(Folder, $"{Guid.NewGuid():N}.tmp"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
        _writer = new BinaryWriter(_file, Encoding.UTF8, leaveOpen: true);
        _reader = new BinaryReader(_file, Encoding.UTF8, leaveOpen: true);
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
            _reader.Dispose();
            _writer.Dispose();
            _file.Dispose();
        }
    }
}
