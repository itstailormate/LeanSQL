using System.IO;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Delete saved data: the text of the last question, and the rules that protect other data. No test touches real data.</summary>
public sealed class SavedDataTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"LeanSQL-test-{Guid.NewGuid():N}");

    public SavedDataTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);

    private string OrganizerPath => Path.Combine(_folder, "organizer.json");
    private FileStream LockOrganizer() => new(OrganizerPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    [Theory]
    [InlineData(SavedDataPart.History, "10 runs of the history")]
    [InlineData(SavedDataPart.Preferences, "your settings, shortcuts, 6 favourites, 4 saved passwords and 3 Table Organizer folders")]
    [InlineData(SavedDataPart.Everything,
        "your settings, shortcuts, 6 favourites, 4 saved passwords, 3 Table Organizer folders and 10 runs of the history")]
    public void The_question_lists_what_goes(SavedDataPart part, string text) => Assert.Equal(text, SavedData.List(part, new(6, 4, 3, 10)));

    [Theory]
    [InlineData(SavedDataPart.History, 0, 1, "1 run of the history")]
    [InlineData(SavedDataPart.History, 0, 0, "the history")]
    [InlineData(SavedDataPart.Preferences, 0, 5, "your settings and shortcuts")]
    [InlineData(SavedDataPart.Everything, 1, 0, "your settings, shortcuts and 1 favourite")]
    public void The_question_does_not_list_what_is_not_there(SavedDataPart part, int favourites, int runs, string text) =>
        Assert.Equal(text, SavedData.List(part, new(favourites, Runs: runs)));

    [Theory]
    [InlineData(SavedDataPart.Everything, 2, "your settings, shortcuts and 2 queries that a crash left")]
    [InlineData(SavedDataPart.Everything, 1, "your settings, shortcuts and 1 query that a crash left")]
    [InlineData(SavedDataPart.History, 2, "the history")]
    public void The_question_lists_the_queries_of_a_crash(SavedDataPart part, int unsaved, string text) =>
        Assert.Equal(text, SavedData.List(part, new(Unsaved: unsaved)));

    [Theory]
    [InlineData(SavedDataPart.Preferences, true, 10, "")]
    [InlineData(SavedDataPart.Preferences, true, 25, "The history then keeps only the 10 newest of its 25 runs. ")]
    [InlineData(SavedDataPart.Preferences, false, 3, "The history is then on again. ")]
    [InlineData(SavedDataPart.Everything, true, 25, "")]
    [InlineData(SavedDataPart.Everything, false, 25, "The history is then on again. ")]
    [InlineData(SavedDataPart.History, false, 25, "")]
    public void The_question_tells_what_happens_to_the_history(SavedDataPart part, bool isOn, int runs, string text) =>
        Assert.Equal(text, SavedData.Effect(part, isOn, runs));

    [Theory]
    [InlineData("LeanSQL:3f2504e0-4f89-11d3-9a0c-0305e82c3301", true)]
    [InlineData("LeanSQL:something else", false)]
    [InlineData("LeanSQL:", false)]
    [InlineData("OtherApp:3f2504e0-4f89-11d3-9a0c-0305e82c3301", false)]
    [InlineData(null, false)]
    public void Only_passwords_of_LeanSQL_count(string? target, bool ours) => Assert.Equal(ours, CredentialStore.IsOurs(target));

    [Fact]
    public void The_organizer_forgets_its_folders_and_does_not_write_them_again()
    {
        var store = new OrganizerStore(_folder);
        store.AddFolder(null, "Lab results");
        store.Clear();
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Empty(store.Folders);

        store.AddFolder(null, "New");
        Assert.Equal("New", Assert.Single(new OrganizerStore(_folder).Folders).Name);
    }

    [Fact]
    public void If_the_file_is_locked_the_organizer_keeps_its_folders()
    {
        var store = new OrganizerStore(_folder);
        store.AddFolder(null, "Lab results");
        using (LockOrganizer()) Assert.Throws<IOException>(store.Clear);
        Assert.Single(store.Folders);
        Assert.Single(new OrganizerStore(_folder).Folders);
    }

    [Fact]
    public void After_a_delete_the_organizer_saves_again_also_if_it_could_not_read_the_file()
    {
        new OrganizerStore(_folder).AddFolder(null, "Old");
        OrganizerStore store;
        using (LockOrganizer()) store = new OrganizerStore(_folder);
        store.AddFolder(null, "A");
        Assert.Equal("Old", Assert.Single(new OrganizerStore(_folder).Folders).Name);
        store.Clear();
        store.AddFolder(null, "B");
        Assert.Equal("B", Assert.Single(new OrganizerStore(_folder).Folders).Name);
    }
}
