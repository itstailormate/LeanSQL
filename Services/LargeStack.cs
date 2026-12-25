using System.Runtime.ExceptionServices;

namespace LeanSQL.Services;

/// <summary>
/// Runs work on a thread with a large stack. The SQL parser goes one level deeper for each UNION, OR, + or bracket of a query, and a
/// query from Excel can have thousands of them. .NET cannot catch a stack that is full: it ends the app, and all unsaved tabs are lost.
/// Use <see cref="ScriptParser.Read"/> to read one script. This class is for work that needs more than one tree.
/// </summary>
public static class LargeStack
{
    /// <summary>Windows reserves only the addresses. It uses the memory when the work needs it.</summary>
    private const int Bytes = 256 * 1024 * 1024;

    /// <summary>A shorter text cannot be too deep for a normal stack, also if it has only brackets.</summary>
    private const int ShortText = 1_000;

    /// <summary>Does the work for a SQL text, and waits for it. An exception of the work comes back to the caller.</summary>
    public static T Run<T>(string sql, Func<T> work)
    {
        if (sql.Length <= ShortText) return work();

        T result = default!;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        }, Bytes) { IsBackground = true, Name = "Large stack" };
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }
}
