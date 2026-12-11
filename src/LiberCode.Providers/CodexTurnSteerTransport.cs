using System.Text.Json;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed partial class CodexCliDriver
{
    // The stdout pump remains the sole reader and observes steer receipts before
    // the normal dispatch queue. Writes share one gate with replies and unloads.
    private sealed class CodexTurnSteerTransport(CodexLiveConnection connection, Func<string?> readThreadId,
        Func<string?> readTurnId, Func<bool> hasCurrentAuth, CancellationToken turnCancellation)
    {
        private static readonly TimeSpan ReceiptLimit = TimeSpan.FromSeconds(5);
        private readonly Lock _sync = new();
        private readonly HashSet<(string Turn, string Id)> _approvals = [];
        private readonly HashSet<string> _observedTerminals = new(StringComparer.Ordinal);
        private PendingWrite? _pending;
        private PendingSettings? _pendingSettings;
        private bool _unprovenWrite;
        private bool _appliedTierChange;
        private bool _retired;
        private bool _overflow;
        private const int MaximumPendingApprovals = 128;

        public bool CanReturnToPool
        {
            // A live thread whose settings changed no longer belongs to its
            // rental's original service-tier scope.
            get { lock (_sync) return !_unprovenWrite && !_appliedTierChange; }
        }

        public bool CanRegister(string turnId)
        {
            lock (_sync)
                return !_retired && !_overflow && !_observedTerminals.Contains(turnId);
        }

        public void Observe(string line)
        {
            // Most messages are text/tool notifications unrelated to this admission guard.
            if (!line.Contains("\"id\"", StringComparison.Ordinal) &&
                !line.Contains("\"turn/completed\"", StringComparison.Ordinal)) return;
            var frame = Parse(line);
            var method = frame.Text("method");
            var body = frame.Field("params");

            lock (_sync)
            {
                if (_pendingSettings is { } settings && frame.IsResponse(settings.Id))
                {
                    var receipt = CodexNativeSteerFrame.ReadSettingsReply(settings.Id, frame);
                    if (settings.Receipt.TrySetResult(receipt) && receipt != CodexNativeSteerFrame.TierReceipt.Unknown)
                    {
                        _unprovenWrite = false;
                        _appliedTierChange |= receipt == CodexNativeSteerFrame.TierReceipt.Applied;
                    }
                }
                if (_pending is { } pending && frame.IsResponse(pending.Id))
                {
                    var receipt = CodexNativeSteerFrame.ReadReply(pending.Id, frame);
                    if (pending.Receipt.TrySetResult(receipt) &&
                        (receipt.Rejected || receipt.AcknowledgedTurnId == pending.ExpectedTurnId))
                        _unprovenWrite = false;
                }

                if (_retired || method is null || body.Text("threadId") is not { Length: > 0 } threadId ||
                    threadId != readThreadId()) return;

                if (method == "turn/completed" && body.Field("turn").Text("id") is { Length: > 0 } terminal)
                {
                    if (_observedTerminals.Count == MaximumPendingApprovals) _overflow = true;
                    else _observedTerminals.Add(terminal);
                    if (_pending is { } sent && sent.ExpectedTurnId == terminal)
                        sent.Receipt.TrySetResult(new(null));
                    if (_pendingSettings is { } changing && changing.ExpectedTurnId == terminal)
                        changing.Receipt.TrySetResult(CodexNativeSteerFrame.TierReceipt.Unknown);
                }
                else if ((IsApproval(method) || method == UserInputRequest) && frame.RpcId() is { } id && body.Text("turnId") is { Length: > 0 } turn)
                {
                    var active = readTurnId();
                    if (active is not null && active != turn) return;
                    if (_approvals.Count == MaximumPendingApprovals) _overflow = true;
                    else _approvals.Add((turn, id));
                }
            }
        }

        public void ApprovalHandled(string turnId, string id)
        {
            lock (_sync) _approvals.Remove((turnId, id));
        }

        public void Retire()
        {
            lock (_sync)
            {
                _retired = true;
                _pending?.Receipt.TrySetResult(new(null));
                _pendingSettings?.Receipt.TrySetResult(CodexNativeSteerFrame.TierReceipt.Unknown);
            }
        }

        // Called under the ownership gate before both writes.
        private bool CanWrite(NativeSteerRequest request) =>
            !_retired && !_overflow && !_unprovenWrite && _pending is null && _pendingSettings is null &&
            request.ThreadId == readThreadId() && request.ExpectedTurnId == readTurnId() &&
            !_observedTerminals.Contains(request.ExpectedTurnId) &&
            !_approvals.Any(key => key.Turn == request.ExpectedTurnId) && hasCurrentAuth() &&
            request.HasLiveLease?.Invoke() != false;

        private async Task<CodexNativeSteerFrame.TierReceipt> ApplyTierAsync(NativeSteerRequest request, CancellationToken ct)
        {
            PendingSettings? pending = null;
            try
            {
                await connection.Writes.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    lock (_sync)
                    {
                        if (!CanWrite(request)) return CodexNativeSteerFrame.TierReceipt.Rejected;
                        pending = new(connection.RequestId(), request.ExpectedTurnId);
                        _pendingSettings = pending;
                        _unprovenWrite = true;
                    }
                    await ProviderWire.SendAsync(connection.Process.StandardInput,
                        CodexNativeSteerFrame.SettingsUpdate(pending.Id, request), ct).ConfigureAwait(false);
                }
                finally { connection.Writes.Release(); }

                return await pending.Receipt.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_sync)
                    if (ReferenceEquals(_pendingSettings, pending)) _pendingSettings = null;
            }
        }

        public async ValueTask<NativeSteerReceipt> SendAsync(NativeSteerRequest request, CancellationToken callerCancellation)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
                turnCancellation, callerCancellation, connection.Output.Disconnected);
            deadline.CancelAfter(ReceiptLimit);
            var ct = deadline.Token;
            PendingWrite? pending = null;
            try
            {
                if (request.ServiceTier is not null)
                {
                    if (request.ServiceTier != "fast" || request.ClientUserMessageId is null || request.HasLiveLease is null)
                        return new(null, Rejected: true);
                    var tier = await ApplyTierAsync(request, ct).ConfigureAwait(false);
                    if (tier == CodexNativeSteerFrame.TierReceipt.Rejected) return new(null, Rejected: true);
                    if (tier is not (CodexNativeSteerFrame.TierReceipt.Applied or CodexNativeSteerFrame.TierReceipt.Unsupported))
                        return new(null);
                }
                await connection.Writes.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    lock (_sync)
                    {
                        if (!CanWrite(request)) return new(null, Rejected: true);

                        pending = new(connection.RequestId(), request.ExpectedTurnId);
                        _pending = pending;
                        _unprovenWrite = true;
                    }
                    await ProviderWire.SendAsync(connection.Process.StandardInput,
                        CodexNativeSteerFrame.Request(pending.Id, request), ct).ConfigureAwait(false);
                }
                finally { connection.Writes.Release(); }

                return await pending.Receipt.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException)
            {
                // No replay. A valid, already observed ACK outranks a concurrent
                // stdout disconnect or final flush failure.
                if (pending?.Receipt.Task.IsCompletedSuccessfully == true)
                    return await pending.Receipt.Task.ConfigureAwait(false);
                return new(null);
            }
            finally
            {
                lock (_sync)
                    if (ReferenceEquals(_pending, pending)) _pending = null;
            }
        }

        private sealed record PendingSettings(int Id, string ExpectedTurnId)
        {
            public TaskCompletionSource<CodexNativeSteerFrame.TierReceipt> Receipt { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed record PendingWrite(int Id, string ExpectedTurnId)
        {
            public TaskCompletionSource<NativeSteerReceipt> Receipt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
