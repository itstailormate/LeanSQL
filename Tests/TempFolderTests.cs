using System.IO;

namespace LeanSQL.Tests;

/// <summary>Tests with real files. Each test has its own temp folder, thus no test touches the files of the user.</summary>
public abstract class TempFolderTests : IDisposable
{
    protected string Folder { get; } = Path.Combine(Path.GetTempPath(), $"LeanSQL-test-{Guid.NewGuid():N}");

    protected TempFolderTests() => Directory.CreateDirectory(Folder);

    public void Dispose()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
    }

    protected string PathOf(string name) => Path.Combine(Folder, name);

    /// <summary>A different program uses the file.</summary>
    protected static FileStream Lock(string path) => new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
}
