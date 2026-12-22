using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>You can always cancel a run, and a cancel never throws an exception: before, during or after the run.</summary>
public class RunLifetimeTests
{
    [Fact]
    public void Cancel_DuringRun_CancelsItsToken()
    {
        var run = new RunLifetime();
        var token = run.Begin();
        run.Cancel();
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public void Cancel_AfterTheRunEnded_DoesNothing()
    {
        // The bug: the app disposed the token source but still kept it. Thus, Cancel (and the close of the tab) threw an exception.
        var run = new RunLifetime();
        run.Begin();
        run.End();
        run.Cancel();
        run.Cancel();
    }

    [Fact]
    public void Cancel_BeforeAnyRun_DoesNothing() => new RunLifetime().Cancel();

    [Fact]
    public void Cancel_WhenACallbackThrows_DoesNotThrow()
    {
        var run = new RunLifetime();
        var token = run.Begin();
        token.Register(() => throw new InvalidOperationException("the command was already gone"));
        run.Cancel();
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public void Begin_Again_EndsThePreviousRun()
    {
        var run = new RunLifetime();
        var first = run.Begin();
        var second = run.Begin();
        run.Cancel();
        Assert.False(first.IsCancellationRequested);
        Assert.True(second.IsCancellationRequested);
        run.End();
        run.End();
    }
}
