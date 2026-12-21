namespace LeanSQL.Services;

/// <summary>
/// The cancellation of one query run. Cancel and End never throw, whatever state the run is in: a query must be
/// cancellable, and its tab closable, at any moment, even after something went wrong mid-run.
/// </summary>
public sealed class RunLifetime
{
    private CancellationTokenSource? _cts;

    /// <summary>Starts a run (ending any previous one) and returns its token.</summary>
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
        catch (AggregateException) { /* a cancel callback failed (e.g. the command was gone): the token is cancelled anyway */ }
    }

    /// <summary>The run is over: forgets the token source before disposing it, so a late Cancel finds nothing.</summary>
    public void End()
    {
        var cts = _cts;
        _cts = null;
        cts?.Dispose();
    }
}
