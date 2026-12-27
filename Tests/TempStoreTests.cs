using System.IO;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The files with the rows of large results: what the app deletes at its start.</summary>
public sealed class TempStoreTests : TempFolderTests
{
    private string Make(string name)
    {
        var path = PathOf(name);
        File.WriteAllText(path, "rows");
        return path;
    }

    /// <summary>A second open LeanSQL locks the files of its results.</summary>
    [Fact]
    public void Files_of_a_crash_go_and_files_in_use_stay()
    {
        var (old, used, last, other) = (Make("a.tmp"), Make("b.tmp"), Make("c.tmp"), Make("notes.txt"));
        using (Lock(used))
            TempStore.DeleteLeftovers(Folder);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(used));
        Assert.False(File.Exists(last)); // the locked file does not stop the others
        Assert.True(File.Exists(other)); // not a file of the app
    }

    /// <summary>A lock on the file makes its last write fail, as a full disk does. The tab must still close, and the file must go.</summary>
    [Fact]
    public void A_file_that_cannot_be_written_still_closes_and_goes()
    {
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        var path = PathOf("full.tmp");
        var store = new TempStore(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, share, 1 << 16, FileOptions.DeleteOnClose));
        using (var other = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, share))
        {
            other.Lock(0, 1 << 20);
            store.Append(w => w.Write("a row"));
            store.Dispose();
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void The_free_space_of_the_disk_is_known() => Assert.InRange(TempStore.FreeSpace(), 1, long.MaxValue - 1);

    [Fact]
    public void A_missing_folder_is_no_problem() => TempStore.DeleteLeftovers(PathOf("missing"));
}
