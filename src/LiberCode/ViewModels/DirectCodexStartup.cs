using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, (CancellationTokenSource Run, DirectStartupOwner Startup)> _directStartupOwners = new();

    // The object's gate serializes the three state transitions and the user
    // stop intent. Cross-window ownership still lives in SQLite's exact CAS.
    private sealed class DirectStartupOwner(SqliteOrchestrationEngine persistence, ProviderStartupReceipt admission)
    {
        private readonly object _sync = new();
        private ProviderStartupReceipt _current = admission;
        private int _stopped;

        internal bool WasStopRequested => Volatile.Read(ref _stopped) != 0;
        internal void Stop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            _ = RecordStopAsync();
        }

        private async Task RecordStopAsync()
        {
            try
            {
                await Task.Run(() =>
                {
                    lock (_sync)
                        if (persistence.TryStopBeforeProviderStartupWrite(_current) is { } stopped)
                            _current = stopped;
                });
            }
            catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
            {
                // The immediate stop flag still prohibits the local writer,
                // even if a different SQLite transaction temporarily won.
                AppDiagnostics.Event("conversation.startup_stop_receipt_failed", error);
            }
        }

        internal async Task ReleaseUnsentAsync()
        {
            Stop();
            try
            {
                await Task.Run(() =>
                {
                    lock (_sync)
                        persistence.TryReleaseUndeliveredProviderStartup(_current);
                });
            }
            catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
            { AppDiagnostics.Event("conversation.startup_release_receipt_failed", error); }
        }

        internal ProviderStartupReceipt? AcceptedForGuide
        {
            get
            {
                lock (_sync)
                    return !WasStopRequested && _current.Phase == ProviderStartupPhase.Accepted ? _current : null;
            }
        }

        internal bool IsDeliveryUnknown
        {
            get { lock (_sync) return _current.Phase == ProviderStartupPhase.WriteMayHaveStarted; }
        }

        internal ChatTurnRecord Settle(string prompt, string transcript, ModelSelection selection,
            IReadOnlyList<TurnActivityItem> activities, IReadOnlyList<MessageAttachment> attachments,
            TurnExecutionInfo execution, TurnWorkLog workLog, TurnReplyReference? replyTo, ReviewSubmissionSnapshot? reviews)
        {
            // Capture and retire the same phase while no detached Stop CAS can
            // interleave; a possibly sent but unacknowledged prompt stays fenced.
            lock (_sync)
                return persistence.AppendProviderStartupTurn(_current, prompt, transcript, selection, activities,
                    attachments, execution, workLog, replyTo, reviews);
        }

        internal CodexStartupBoundary Gate => new(
            token => ChangeAsync(persistence.TryAdvanceProviderStartup, token),
            token => ChangeAsync(persistence.TryMarkProviderStartupWrite, token),
            () => ChangeAsync(persistence.TryAbandonProviderStartupBeforePhysicalWrite, CancellationToken.None, refuseStopping: false),
            token => ChangeAsync(persistence.TryAcknowledgeProviderStartup, token, refuseStopping: false));

        private ValueTask<bool> ChangeAsync(Func<ProviderStartupReceipt, ProviderStartupReceipt?> advance,
            CancellationToken token, bool refuseStopping = true) => new(Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (refuseStopping && WasStopRequested) return false;
                if (advance(_current) is not { } next) return false;
                _current = next;
                return !refuseStopping || !WasStopRequested;
            }
        }, token));
    }
}
