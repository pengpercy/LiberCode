using Avalonia.Threading;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Updates;

namespace LiberCode.Helpers;

internal static class AppDiagnostics
{
    private static LocalDiagnosticLog? _log;
    private static volatile string _phase = "entry";

    public static void Start()
    {
        try { _log = new(LocalDiagnosticLog.DefaultDirectory()); }
        catch (Exception) { return; }
        GitChildDiagnostics.Observed -= RecordGitChild;
        GitChildDiagnostics.Observed += RecordGitChild;
        Event("process.start");
        Event("app.version-" + AppVersionProvider.GetCurrentVersion(typeof(App).Assembly));
        Event("process.arch-" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Event("process.unhandled", args.ExceptionObject as Exception, args.IsTerminating ? 1 : 0);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Event("process.exit", value: Environment.ExitCode);
        TaskScheduler.UnobservedTaskException += (_, args) => Event("task.unobserved", args.Exception);
    }

    private static void RecordGitChild(GitChildObservation observation)
    {
        var suffix = observation.Stage switch
        {
            GitChildStage.Started => "started",
            GitChildStage.StartFailed => "start-failed",
            GitChildStage.Cancelled => "cancelled",
            GitChildStage.Failed => "failed",
            _ => "exit-" + observation.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        _log?.Write($"git.child.{observation.Operation}.{suffix}", value: observation.Pid,
            phase: _phase, elapsedMicroseconds: observation.ElapsedMicroseconds);
    }

    public static void RecordPreviousDesktopRun()
    {
        var code = _log?.ReadPreviousDesktopRun() switch
        {
            PreviousDesktopRun.NormalExit => "startup.previous-run.normal-exit",
            PreviousDesktopRun.ClosureNotRecorded => "startup.previous-run.closure-not-recorded",
            PreviousDesktopRun.FailureRecorded => "startup.previous-run.failure-recorded",
            PreviousDesktopRun.Unclassified => "startup.previous-run.unclassified",
            _ => null
        };
        if (code is not null) Event(code);
    }

    public static void AttachDispatcher()
    {
        if (_log is not null)
            Dispatcher.UIThread.UnhandledException += (_, args) => Event("dispatcher.unhandled", args.Exception);
    }

    public static void Phase(string phase)
    {
        _phase = phase;
        Event("startup.phase");
    }

    public static void Event(string code, Exception? exception = null, int? value = null) =>
        _log?.Write(code, exception, value, _phase);

    public static async Task ObserveStartupAsync(string taskCode, Func<Task> start)
    {
        Event(taskCode + ".start");
        try
        {
            await start().ConfigureAwait(false);
            Event(taskCode + ".complete");
        }
        catch (OperationCanceledException) { Event(taskCode + ".cancelled"); }
        catch (Exception exception) { Event(taskCode + ".failed", exception); }
    }
}
