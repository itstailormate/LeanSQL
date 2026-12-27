using System.Collections.Concurrent;
using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The names of the tables that all tabs share. A load that failed must not stay, because then there is no autocomplete.</summary>
public class SqlCatalogTests
{
    private readonly ConcurrentDictionary<string, Task<string?>> _known = new();

    [Fact]
    public async Task One_load_is_for_all_tabs()
    {
        var loads = 0;
        Task<string?> Load() { loads++; return Task.FromResult<string?>("names"); }
        Assert.Equal("names", await SqlCatalog.GetAsync(_known, "a", Load));
        Assert.Equal("names", await SqlCatalog.GetAsync(_known, "a", Load));
        Assert.Equal(1, loads);
    }

    /// <summary>After a lost connection, SqlClient refuses the next connections immediately, without a wait.</summary>
    [Fact]
    public async Task A_load_that_fails_immediately_runs_again()
    {
        Assert.Null(await SqlCatalog.GetAsync(_known, "a", () => Task.FromResult<string?>(null)));
        Assert.Equal("names", await SqlCatalog.GetAsync(_known, "a", () => Task.FromResult<string?>("names")));
    }

    [Fact]
    public async Task A_load_that_fails_after_a_time_runs_again()
    {
        var first = new TaskCompletionSource<string?>();
        var waiting = SqlCatalog.GetAsync(_known, "a", () => first.Task);
        first.SetResult(null);
        Assert.Null(await waiting);
        Assert.Equal("names", await SqlCatalog.GetAsync(_known, "a", () => Task.FromResult<string?>("names")));
    }

    /// <summary>The user refreshed the explorer while an old load still ran. The end of the old load does not remove the new names.</summary>
    [Fact]
    public async Task An_old_load_does_not_remove_a_newer_one()
    {
        var old = new TaskCompletionSource<string?>();
        var waiting = SqlCatalog.GetAsync(_known, "a", () => old.Task);
        _known.Clear();
        await SqlCatalog.GetAsync(_known, "a", () => Task.FromResult<string?>("new"));
        old.SetResult(null);
        await waiting;
        Assert.Equal("new", await SqlCatalog.GetAsync(_known, "a", () => Task.FromResult<string?>("not read")));
    }
}
