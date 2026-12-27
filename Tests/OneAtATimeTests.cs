using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>SmartAssist checks a long script for seconds. A check for each pause in the typing would fill the memory.</summary>
public class OneAtATimeTests
{
    private readonly List<TaskCompletionSource> _runs = new();
    private readonly OneAtATime _check;

    public OneAtATimeTests() => _check = new OneAtATime(() =>
    {
        _runs.Add(new TaskCompletionSource());
        return _runs[^1].Task;
    });

    [Fact]
    public async Task Many_requests_during_a_run_become_one_more_run()
    {
        var all = _check.RunAsync();
        Assert.False(_check.IsOutdated);
        await _check.RunAsync();
        await _check.RunAsync();
        Assert.Single(_runs);
        Assert.True(_check.IsOutdated);

        _runs[0].SetResult();
        Assert.Equal(2, _runs.Count);
        Assert.False(_check.IsOutdated);
        _runs[1].SetResult();
        await all;
        Assert.Equal(2, _runs.Count);
    }

    [Fact]
    public async Task A_run_that_fails_does_not_stop_the_next_one()
    {
        var first = _check.RunAsync();
        _runs[0].SetException(new InvalidOperationException());
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        _ = _check.RunAsync();
        Assert.Equal(2, _runs.Count);
    }
}
