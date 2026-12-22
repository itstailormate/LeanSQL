namespace LeanSQL.Services;

/// <summary>
/// The cancellation of one query run. Cancel and End never throw an exception, in all states of the run. You must be able to cancel
/// a query, and close its tab, at all times. This is also true after an error during the run.
/// </summary>
public sealed class RunLifetime
{
    private CancellationTokenSource? _cts;

    /// <summary>Starts a run (and ends the previous run) and returns its token.</summary>
    public CancellationToken Begin()
    {
        End();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    public void Cancel()
    {
        var cts = _cts;
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { /* already ended */ }
        catch (AggregateException) { /* a cancel callback failed (for example, the command was gone). The token is cancelled, although the callback failed. */ }
    }

    /// <summary>
    /// The run is complete. The method removes the token source before it disposes it. Thus, a late Cancel finds
    /// nothing.
    /// </summary>
    public void End()
    {
        var cts = _cts;
        _cts = null;
        cts?.Dispose();
    }
}
