using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>A run can always be cancelled, and cancelling never throws: before, during or after the run.</summary>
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
        // The bug: the token source was disposed but still held, so Cancel (and closing the tab) threw.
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
