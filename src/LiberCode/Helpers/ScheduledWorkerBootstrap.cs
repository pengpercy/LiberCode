using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;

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

    internal static IDisposable? TryAdmit(string databasePath, Func<string, bool> optedIn)
    {
        if (!CanAdmit(databasePath, optedIn)) return null;
        var lease = ScheduledWorkerLease.TryAcquire(databasePath, ScheduledWorkerRole.Worker);
        if (lease is null || CanAdmit(databasePath, optedIn)) return lease;
        lease.Dispose();
        return null;
    }

    internal static bool CanAdmit(string databasePath, Func<string, bool> optedIn) =>
        optedIn(databasePath) && IsRegularExisting(databasePath) &&
        IsRegularExisting(databasePath + ".schedules.db") &&
        !ScheduledWorkerLease.IsHeld(databasePath, ScheduledWorkerRole.Foreground);

    // Production calls this with the worker lease already held. Re-check
    // registration and foreground ownership immediately before opening SQLite.
    internal static SqliteOrchestrationEngine? OpenAdmittedDatabase(string databasePath, Func<string, bool> optedIn) =>
        CanAdmit(databasePath, optedIn) ? SqliteOrchestrationEngine.OpenRegisteredWorkerSchema(databasePath) : null;

    private static bool IsRegularExisting(string path)
    {
        try { return new FileInfo(path) is { Exists: true, LinkTarget: null }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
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
