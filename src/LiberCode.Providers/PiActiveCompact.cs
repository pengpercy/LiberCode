using System.Text.Json;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

// A single-reader Pi process. A native terminal signal closes admission but
// does not retire a compact already written to this same process.
internal sealed class PiActiveCompact(ProviderSetup.RpcProcess rpc, NativeSteerTurnIdentity identity, CancellationToken lifetime)
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writer = new(1, 1);
    private bool _terminal;
    private bool _promptAccepted;
    private int _approvals;
    private Pending? _pending;

    internal sealed class Pending(string? instructions)
    {
        internal string? Instructions { get; } = instructions;
        internal string AdmissionId { get; } = Guid.NewGuid().ToString("N");
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal string ProbeId { get; } = Guid.NewGuid().ToString("N");
        internal TaskCompletionSource<NativeSteerReceipt> Receipt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // These fields are only used by the single consumer of the wire reader.
        internal bool Sent { get; set; }
        internal bool Started { get; set; }
        internal bool CheckingState { get; set; }
    }

    internal bool Available
    {
        get { lock (_gate) return _promptAccepted && !_terminal && _approvals == 0 && _pending is null; }
    }

    internal bool SawTerminal { get { lock (_gate) return _terminal; } }
    internal Pending? Current { get { lock (_gate) return _pending; } }

    internal void Observe(JsonElement frame)
    {
        lock (_gate)
        {
            if (frame.Text("type") is "agent_end" or "agent_settled") _terminal = true;
            if (frame.Text("type") == "response" && frame.Text("id") == "prompt" &&
                frame.Text("command") == "prompt" && frame.Field("success").ValueKind == JsonValueKind.True)
                _promptAccepted = true;
            if (frame.Text("type") == "extension_ui_request" && frame.Text("method") is "confirm" or "select" or "input" or "editor")
                _approvals++;
        }
    }

    internal void ApprovalHandled()
    {
        lock (_gate) if (_approvals > 0) _approvals--;
    }

    internal async Task SendFrameAsync(string frame, CancellationToken token)
    {
        await _writer.WaitAsync(token);
        try { await rpc.SendAsync(frame, token); }
        finally { _writer.Release(); }
    }

    internal async ValueTask<NativeSteerReceipt> SendCompactAsync(NativeSteerRequest request, CancellationToken token)
    {
        if (request.ThreadId != identity.ThreadId || request.ExpectedTurnId != identity.NativeTurnId ||
            !ProviderSetup.TryParsePiCompact(request.Text, out var instructions) || instructions is { Length: > 16000 })
            return new(null, Rejected: true);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        Pending pending;
        await _writer.WaitAsync(ct);
        try
        {
            lock (_gate)
            {
                if (!_promptAccepted || _terminal || _approvals != 0 || _pending is not null)
                    return new(null, Rejected: true);
                pending = _pending = new(instructions);
            }
            await rpc.SendAsync("{\"id\":" + Quote(pending.AdmissionId) + ",\"type\":\"get_state\"}", ct);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException)
        {
            rpc.Stop();
            throw new IOException("Pi compact admission was not confirmed.", error);
        }
        finally { _writer.Release(); }

        try { return await pending.Receipt.Task.WaitAsync(ct); }
        catch (OperationCanceledException)
        {
            bool close;
            lock (_gate)
            {
                // A missing read-only admission response must not stop an
                // otherwise active inference that we did not compact.
                close = pending.Sent || _terminal || lifetime.IsCancellationRequested;
                if (ReferenceEquals(_pending, pending))
                {
                    _pending = null;
                    pending.Receipt.TrySetCanceled(ct);
                }
            }
            // Pi's generic abort may not cover a dispatched manual
            // compaction. Stop the exact process rather than repeating it.
            if (close) rpc.Stop();
            throw;
        }
    }

    internal async Task<bool> SendVerifiedCompactAsync(Pending pending, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);
        try
        {
            lock (_gate)
            {
                if (!_promptAccepted || _terminal || _approvals != 0 || !ReferenceEquals(_pending, pending) || pending.Sent)
                    return false;
                pending.Sent = true;
            }
            var content = pending.Instructions is { } instructions ? ",\"customInstructions\":" + Quote(instructions) : "";
            await rpc.SendAsync("{\"id\":" + Quote(pending.Id) + ",\"type\":\"compact\"" + content + "}", ct);
            return true;
        }
        finally { _writer.Release(); }
    }

    internal void Finish(Pending pending, bool? accepted)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_pending, pending)) return;
            _pending = null;
        }
        if (accepted is null) pending.Receipt.TrySetException(new IOException("Pi compact state was not confirmed."));
        else pending.Receipt.TrySetResult(accepted.Value ? new(identity.NativeTurnId) : new(null, Rejected: true));
    }

    internal void CloseAdmission()
    {
        lock (_gate) _terminal = true;
    }

    internal void Retire()
    {
        CloseAdmission();
        if (Current is { } pending) Finish(pending, null);
    }
}
