using System.IO;
using System.Text;

namespace LeanSQL.Services;

/// <summary>
/// An append-only scratch file in %TEMP%\LeanSQL that Windows deletes when it is closed
/// (FileOptions.DeleteOnClose), even if the app crashes. Safe to append on one thread while
/// reading on another.
/// </summary>
internal sealed class TempStore : IDisposable
{
    private readonly object _gate = new();
    private readonly FileStream _file;
    private readonly BinaryWriter _writer;
    private readonly BinaryReader _reader;
    private bool _atEnd = true; // skip seeking (which flushes the write buffer) on back-to-back appends

    public TempStore()
    {
        var folder = Path.Combine(Path.GetTempPath(), "LeanSQL");
        Directory.CreateDirectory(folder);
        _file = new FileStream(Path.Combine(folder, $"{Guid.NewGuid():N}.tmp"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
        _writer = new BinaryWriter(_file, Encoding.UTF8, leaveOpen: true);
        _reader = new BinaryReader(_file, Encoding.UTF8, leaveOpen: true);
    }

    /// <summary>Writes one record; returns where it starts. A failed write leaves no partial record behind.</summary>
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
                try { _file.SetLength(start); } catch (IOException) { /* file unusable either way */ }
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

    /// <summary>Every record in write order. Appends made while iterating are included.</summary>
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
