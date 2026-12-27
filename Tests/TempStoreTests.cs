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

    [Fact]
    public void A_missing_folder_is_no_problem() => TempStore.DeleteLeftovers(PathOf("missing"));
}
