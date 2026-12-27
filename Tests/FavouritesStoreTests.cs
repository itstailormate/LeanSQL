using System.ComponentModel;
using System.IO;
using LeanSQL.Models;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Favourites: a change never removes the favourites of another window or of a file that the app cannot read. No test touches real data.</summary>
public sealed class FavouritesStoreTests : TempFolderTests
{
    private const string FileName = "favourites.json";

    private readonly Dictionary<Guid, string> _passwords = new();

    private string FilePath => PathOf(FileName);

    /// <summary>One window of LeanSQL.</summary>
    private FavouritesStore Window() => new(Folder, (id, _, password) => _passwords[id] = password, id => _passwords.Remove(id));

    private static ConnectionProfile Favourite(string name) =>
        new() { Name = name, Server = "sqlserver01", Auth = AuthKind.SqlLogin, UserName = "reader", RememberPassword = true };

    private static string Names(FavouritesStore store) => string.Join(",", store.Items.Select(p => p.Name));

    [Fact]
    public void Two_windows_keep_the_favourites_of_each_other()
    {
        var first = Window();
        var second = Window();
        first.Upsert(Favourite("one"), "a");
        second.Upsert(Favourite("two"), "b");
        Assert.Equal("one,two", Names(second));
        Assert.Equal("one,two", Names(Window()));
    }

    [Fact]
    public void A_remove_keeps_the_favourites_of_the_other_window()
    {
        var one = Favourite("one");
        Window().Upsert(one, "a");
        var first = Window();
        Window().Upsert(Favourite("two"), "b");
        first.Remove(one);
        Assert.Equal("two", Names(Window()));
        Assert.Equal("b", Assert.Single(_passwords).Value);
    }

    [Fact]
    public void A_changed_favourite_stays_one_favourite()
    {
        var one = Favourite("one");
        var store = Window();
        store.Upsert(one, "a");
        var changed = one.Clone();
        changed.Name = "new name";
        store.Upsert(changed, "b");
        Assert.Equal("new name", Names(Window()));
        Assert.Equal("b", _passwords[one.Id]);
    }

    [Fact]
    public void If_the_file_is_locked_nothing_changes()
    {
        var one = Favourite("one");
        var store = Window();
        store.Upsert(one, "a");
        using (Lock(FilePath))
        {
            Assert.Throws<IOException>(() => store.Upsert(Favourite("two"), "b"));
            var changed = one.Clone();
            changed.RememberPassword = false;
            Assert.Throws<IOException>(() => store.Upsert(changed, null));
            Assert.Throws<IOException>(() => store.Remove(one));
        }
        Assert.Equal("one", Names(store));
        Assert.Equal("one", Names(Window()));
        Assert.Equal("a", Assert.Single(_passwords).Value);
    }

    [Fact]
    public void A_file_that_is_locked_at_the_start_keeps_its_favourites()
    {
        Window().Upsert(Favourite("one"), "a");
        FavouritesStore store;
        using (Lock(FilePath)) store = Window(); // the main window must open
        Assert.Empty(store.Items);
        store.Upsert(Favourite("two"), "b");
        Assert.Equal("one,two", Names(Window()));
    }

    [Fact]
    public void If_the_save_fails_the_password_stays()
    {
        var one = Favourite("one");
        Window().Upsert(one, "a");
        var store = Window();
        Directory.CreateDirectory(FilePath + ".tmp"); // the app can read the file, but the write fails
        Assert.Throws<UnauthorizedAccessException>(() => store.Upsert(one, "b"));
        Assert.Throws<UnauthorizedAccessException>(() => store.Remove(one));
        Assert.Equal("one", Names(store));
        Assert.Equal("a", _passwords[one.Id]);
    }

    [Fact]
    public void If_windows_does_not_save_the_password_the_favourite_does_not_change()
    {
        var one = Favourite("one");
        Window().Upsert(one, "a");
        var store = new FavouritesStore(Folder, (_, _, _) => throw new Win32Exception(5), _ => { });
        var changed = one.Clone();
        changed.Name = "new name";
        Assert.Throws<Win32Exception>(() => store.Upsert(changed, "b"));
        Assert.Equal("one", Names(store));
        Assert.Equal("one", Names(Window()));
    }

    [Fact]
    public void A_damaged_file_is_kept_as_a_copy()
    {
        File.WriteAllText(FilePath, "{");
        var store = Window();
        Assert.Empty(store.Items);
        store.Upsert(Favourite("one"), "a");
        Assert.Equal("{", File.ReadAllText(FilePath + ".bad"));
        Assert.Equal("one", Names(Window()));
    }

    [Fact]
    public void Delete_saved_data_deletes_the_copy_too()
    {
        File.WriteAllText(FilePath, "{");
        var store = Window();
        store.Upsert(Favourite("one"), "a");
        store.Clear();
        Assert.Empty(store.Items);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public void Without_a_file_there_are_no_favourites_and_no_copy()
    {
        Assert.Empty(Window().Items);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    /// <summary>The user took "Sales (prod)" as a pattern for a different server or login.</summary>
    [Theory]
    [InlineData("Sales (test)", "sqlserver02", "reader", "Sales (test)")]
    [InlineData("Sales (prod)", "sqlserver02", "reader", "sqlserver02")]
    [InlineData("Sales (prod)", "sqlserver01", "writer", "Sales (prod) (writer)")]
    public void A_second_favourite_does_not_get_the_same_name(string name, string server, string user, string expected)
    {
        var changed = new ConnectionProfile { Name = name, Server = server, Auth = AuthKind.SqlLogin, UserName = user };
        Assert.Equal(expected, changed.NameBeside(Favourite("Sales (prod)")));
    }

    [Fact]
    public void A_second_favourite_with_the_Windows_login_has_that_in_its_name() =>
        Assert.Equal("Sales (Windows)", new ConnectionProfile { Name = "Sales", Server = "sqlserver01" }.NameBeside(Favourite("Sales")));
}
