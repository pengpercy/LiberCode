using System.Runtime.ExceptionServices;
using Avalonia.Controls;
using Avalonia.Threading;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.Helpers;

internal enum StartupStorageFailure { Busy, Unavailable, Incompatible }

internal sealed class DesktopStartupStorageException(StartupStorageFailure failure, Exception cause)
    : Exception("This startup cannot open the workspace database.", cause)
{
    internal StartupStorageFailure Failure { get; } = failure;
}

/// <summary>Owns pre-window recovery only; never replaces or resets storage.</summary>
internal sealed class DesktopStartupRecovery(
    Func<CancellationToken, Task<Window>> open,
    Action<Window> showMain,
    Action<int> exit) : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private DesktopStartupRecoveryWindow? _recovery;
    private Window? _main;
    private bool _attempting;
    private bool _started;
    private bool _hasReadyWindow;
    private bool _exiting;
    private bool _disposed;

    internal Window? RecoveryWindow => _recovery;

    internal void Start()
    {
        if (_started || _lifetime.IsCancellationRequested) return;
        _started = true;
        _ = TryOpenAsync();
    }

    private async Task TryOpenAsync()
    {
        if (_attempting || _main is not null || _hasReadyWindow || _exiting) return;
        _attempting = true;
        _recovery?.SetAttempting(true);
        try
        {
            var window = await open(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) { window.Close(); return; }
            _main = window;
            window.Opened += MainOpened;
            window.Closed += MainClosed;
            showMain(window);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (_lifetime.IsCancellationRequested) return;
            if (error is DesktopStartupStorageException or SqliteException && Classify(error) is { } kind)
                Dispatcher.UIThread.Post(() => ShowRecovery(kind));
            else
            {
                var fatal = ExceptionDispatchInfo.Capture(error);
                Dispatcher.UIThread.Post(fatal.Throw);
            }
        }
        finally
        {
            _attempting = false;
            _recovery?.SetAttempting(false);
            if (_disposed) _lifetime.Dispose();
        }
    }

    internal static StartupStorageFailure? Classify(Exception error) => error switch
    {
        SqliteException { SqliteErrorCode: 5 or 6 } => StartupStorageFailure.Busy,
        SqliteException { SqliteErrorCode: 3 or 8 or 14 } or UnauthorizedAccessException or IOException
            => StartupStorageFailure.Unavailable,
        DesktopStartupStorageException failure => failure.Failure,
        _ => null
    };

    private void ShowRecovery(StartupStorageFailure kind)
    {
        if (_hasReadyWindow || _exiting) return;
        AppDiagnostics.Event($"desktop.storage_startup.{kind.ToString().ToLowerInvariant()}");
        if (_recovery is null)
        {
            _recovery = new DesktopStartupRecoveryWindow();
            _recovery.RetryRequested += Retry;
            _recovery.ExitRequested += RequestExit;
            _recovery.Closing += (_, args) =>
            {
                if (_hasReadyWindow || _exiting) return;
                args.Cancel = true;
                RequestExit();
            };
        }
        _recovery.Present(kind);
        if (!_recovery.IsVisible) _recovery.Show();
    }

    private void Retry() => _ = TryOpenAsync();

    private void RequestExit()
    {
        if (_exiting || _hasReadyWindow) return;
        _exiting = true;
        _lifetime.Cancel();
        Dispatcher.UIThread.Post(() => exit(1));
    }

    private void MainOpened(object? sender, EventArgs args)
    {
        if (sender is not Window window || !ReferenceEquals(_main, window) || _exiting || !window.IsVisible) return;
        _hasReadyWindow = true;
        if (_recovery is { } recovery)
        {
            _recovery = null;
            recovery.Close();
        }
    }

    private void MainClosed(object? sender, EventArgs args)
    {
        if (sender is not Window window || !ReferenceEquals(_main, window)) return;
        Detach(window);
        _main = null;
        if (!_hasReadyWindow) RequestExit();
    }

    private void Detach(Window window)
    {
        window.Opened -= MainOpened;
        window.Closed -= MainClosed;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _exiting = true;
        _lifetime.Cancel();
        if (_main is { } main) Detach(main);
        _main = null;
        if (_recovery is { } recovery)
        {
            _recovery = null;
            recovery.Close();
        }
        if (!_attempting) _lifetime.Dispose();
    }
}
