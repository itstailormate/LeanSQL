using System.Diagnostics;
using System.IO;
using System.Text;
using LeanSQL.Services;
using LeanSQL.Services.History;
using LeanSQL.Views;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The copy of the unsaved queries for the time after a crash. All tests use a temp folder.</summary>
public sealed class RecoveryStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"LeanSQL-test-{Guid.NewGuid():N}");
    private readonly HashSet<int> _running = new();
    private bool _historyIsOn = true;

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    /// <summary>The store of a LeanSQL that runs. The process id is also its start time.</summary>
    private RecoveryStore Start(int process)
    {
        _running.Add(process);
        return new RecoveryStore(_folder, process, process, (id, started) => _running.Contains(id) && id == started, () => _historyIsOn);
    }

    private void Crash(int process) => _running.Remove(process);

    private static UnsavedQuery Query(string sql, string server = "sqlserver01", string user = "anna", int number = 1) =>
        new(server, user, "SalesDb", number, null, null, null, sql);

    private static void Save(RecoveryStore store, params UnsavedQuery[] queries)
    {
        store.Save(() => queries);
        Assert.True(store.Finish());
    }

    private string[] Files => Directory.Exists(_folder) ? Directory.GetFiles(_folder) : Array.Empty<string>();

    private static IEnumerable<string> Sql(RecoveryStore store, string server = "sqlserver01", string user = "anna") =>
        store.LeftOver(server, user).Select(q => q.Sql);

    [Fact]
    public void After_a_crash_the_queries_are_there_with_all_their_details()
    {
        var written = new DateTime(2026, 12, 25, 10, 11, 12, DateTimeKind.Utc).AddTicks(1234567);
        var query = new UnsavedQuery("sqlserver01", "anna", "SalesDb", 3, "Late orders", @"C:\Queries\orders.sql", written, "SELECT N'ő';\r\n");
        Save(Start(1), query);
        Crash(1);
        Assert.Equal(query, Assert.Single(Start(2).LeftOver("sqlserver01", "anna")));
    }

    [Fact]
    public void The_file_does_not_show_the_sql()
    {
        Save(Start(1), Query("SELECT Secret_Column"));
        var bytes = File.ReadAllBytes(Assert.Single(Files));
        Assert.DoesNotContain("Secret_Column", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("Secret_Column", Encoding.Unicode.GetString(bytes));
    }

    [Fact]
    public void The_queries_of_a_LeanSQL_that_runs_are_not_left_over()
    {
        Save(Start(1), Query("SELECT 1"));
        Assert.Empty(Start(2).LeftOver("sqlserver01", "anna"));
        Assert.Equal(0, Start(2).LeftOverCount);
    }

    /// <summary>Windows uses the id of a process again.</summary>
    [Fact]
    public void A_new_process_with_the_same_id_does_not_hide_the_queries()
    {
        var old = new RecoveryStore(_folder, 1, 99, (_, _) => true, () => true); // process 1, started at 99
        Save(old, Query("SELECT 1"));
        Assert.Equal(new[] { "SELECT 1" }, Sql(Start(1)));
    }

    [Fact]
    public void Only_the_queries_of_this_server_and_login_come_back()
    {
        Save(Start(1), Query("A"), Query("B", server: "sqlserver02"), Query("C", user: "admin"), Query("D", server: "SQLSERVER01"));
        Crash(1);
        var store = Start(2);
        Assert.Equal(new[] { "A", "D" }, Sql(store));
        Assert.Equal(4, store.LeftOverCount);
    }

    [Fact]
    public void After_the_answer_the_queries_of_other_servers_stay()
    {
        Save(Start(1), Query("A"), Query("B", server: "sqlserver02"));
        Crash(1);
        var store = Start(2);
        store.RemoveLeftOver("sqlserver01", "anna");
        Assert.Empty(Sql(store));
        Assert.Equal(new[] { "B" }, Sql(store, "sqlserver02"));

        store.RemoveLeftOver("sqlserver02", "anna");
        Assert.Empty(Files);
    }

    [Fact]
    public void The_queries_of_two_crashes_come_back_together()
    {
        Save(Start(1), Query("A"));
        Crash(1);
        Save(Start(2), Query("B"));
        Crash(2);
        Assert.Equal(new[] { "A", "B" }, Sql(Start(3)).Order());
    }

    [Fact]
    public void An_answer_does_not_remove_the_copy_of_a_LeanSQL_that_runs()
    {
        Save(Start(1), Query("A"));
        Start(2).RemoveLeftOver("sqlserver01", "anna");
        Crash(1);
        Assert.Equal(new[] { "A" }, Sql(Start(3)));
    }

    [Fact]
    public void SQL_with_a_password_too_long_SQL_and_empty_SQL_are_left_out()
    {
        Save(Start(1), Query("ALTER LOGIN anna WITH PASSWORD = 'secret'"), Query(new string('x', RunRecord.MaxSqlLength + 1)), Query(" \r\n"), Query("SELECT 1"));
        Crash(1);
        Assert.Equal(new[] { "SELECT 1" }, Sql(Start(2)));
    }

    [Fact]
    public void A_query_that_gets_a_password_leaves_the_file()
    {
        var store = Start(1);
        Save(store, Query("ALTER LOGIN anna"));
        Assert.Single(Files);
        Save(store, Query("ALTER LOGIN anna WITH PASSWORD = 'secret'"));
        Assert.Empty(Files);
    }

    [Fact]
    public void If_the_history_is_off_nothing_goes_to_the_disk()
    {
        _historyIsOn = false;
        Save(Start(1), Query("SELECT 1"));
        Assert.Empty(Files);
    }

    [Fact]
    public void If_the_user_switches_the_history_off_the_file_goes_and_an_old_crash_stays()
    {
        Save(Start(1), Query("from the crash"));
        Crash(1);
        var store = Start(2);
        Save(store, Query("SELECT 1"));
        _historyIsOn = false;
        Save(store, Query("SELECT 1"));
        Assert.Single(Files);
        Assert.Equal(new[] { "from the crash" }, Sql(store));
    }

    [Fact]
    public void Without_unsaved_queries_there_is_no_file()
    {
        var store = Start(1);
        Save(store, Query("SELECT 1"));
        Save(store);
        Assert.Empty(Files);
    }

    [Fact]
    public void A_normal_close_deletes_the_file_also_if_a_write_waits()
    {
        var store = Start(1);
        store.Save(() => { Thread.Sleep(100); return new[] { Query("SELECT 1") }; });
        store.Delete();
        Assert.Empty(Files);
    }

    [Fact]
    public void Delete_all_removes_the_files_and_the_next_change_writes_again()
    {
        Save(Start(1), Query("A"));
        Crash(1);
        var store = Start(2);
        Save(store, Query("B"));
        File.WriteAllText(Path.Combine(_folder, "settings.json"), "{}");
        store.DeleteAll();
        Assert.EndsWith("settings.json", Assert.Single(Files));

        Save(store, Query("B"));
        Assert.Equal(2, Files.Length);
    }

    [Fact]
    public void A_damaged_file_does_not_hide_the_others()
    {
        Save(Start(1), Query("A"));
        Crash(1);
        File.WriteAllText(Path.Combine(_folder, "recovery-7-7.dat"), "not encrypted");
        Assert.Equal(new[] { "A" }, Sql(Start(2)));
    }

    [Fact]
    public void A_write_that_fails_is_known_and_the_next_one_tries_again()
    {
        File.WriteAllText(_folder, "a file in place of the folder");
        var store = Start(1);
        store.Save(() => new[] { Query("A") });
        Assert.False(store.Finish());
        File.Delete(_folder);
        Save(store, Query("A"));
        Assert.Single(Files);
    }

    [Fact]
    public void A_close_never_fails()
    {
        var store = Start(1);
        store.Save(() => throw new InvalidOperationException("not expected"));
        Assert.False(store.Finish());
        store.Delete();
        Assert.Empty(Files);
    }

    [Fact]
    public void This_process_runs_and_a_different_start_time_is_a_different_process()
    {
        using var me = Process.GetCurrentProcess();
        Assert.True(RecoveryStore.IsRunning(me.Id, RecoveryStore.StartOf(me)));
        Assert.False(RecoveryStore.IsRunning(me.Id, RecoveryStore.StartOf(me) - 1));
        Assert.False(RecoveryStore.IsRunning(int.MaxValue, 1));
    }

    [Fact]
    public void A_recovered_tab_gets_its_number_back_if_it_is_free()
    {
        var numbers = new TabNumbers();
        Assert.Equal(new[] { 1, 2 }, new[] { numbers.Take(), numbers.Take() });
        Assert.Equal(5, numbers.Take(5));
        Assert.Equal(6, numbers.Take(2)); // Query 2 is open
        Assert.Equal(4, numbers.Take(4));
        Assert.Equal(7, numbers.Take());
    }
}
