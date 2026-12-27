namespace LeanSQL.Services;

/// <summary>
/// Work that must not run two times at the same moment. All requests during a run become one more run at its end.
/// Use it from one thread (the UI thread).
/// </summary>
public sealed class OneAtATime(Func<Task> work)
{
    private bool _running;

    /// <summary>A newer request waits. Thus, nobody needs the result of the current run.</summary>
    public bool IsOutdated { get; private set; }

    public async Task RunAsync()
    {
        if (_running)
        {
            IsOutdated = true;
            return;
        }
        _running = true;
        try
        {
            do
            {
                IsOutdated = false;
                await work();
            }
            while (IsOutdated);
        }
        finally
        {
            _running = false;
        }
    }
}
