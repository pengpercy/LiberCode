namespace LiberCode.Helpers;

/// <summary>Process lifetime for the fixed, windowless scheduled-worker entry point.</summary>
internal sealed class ScheduledWorkerBootstrap : IDisposable
{
    internal const string Argument = "--scheduled-worker";
    private readonly CancellationTokenSource _stopping = new();
    private readonly Timer _deadline;
    private int _exitCode;

    internal ScheduledWorkerBootstrap(string databasePath)
    {
        DatabasePath = databasePath;
        _deadline = new Timer(_ => RequestStop(124), null, TimeSpan.FromMinutes(15), Timeout.InfiniteTimeSpan);
    }

    internal string DatabasePath { get; }
    internal CancellationToken Stopping => _stopping.Token;
    internal int ExitCode => Volatile.Read(ref _exitCode);

    internal void RequestStop(int exitCode)
    {
        Interlocked.CompareExchange(ref _exitCode, exitCode, 0);
        try { _stopping.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _deadline.Dispose();
        _stopping.Dispose();
    }
}
