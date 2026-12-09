using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

/// <summary>Agy 1.5+ interprets a concurrent session/prompt as guidance. ACP returns a
/// correlated result for that request, but never confirms the identity of a native turn.</summary>
internal sealed partial class AntigravityPromptFollowUp : IDisposable
{
    private readonly object _gate = new();
    private readonly NativeSteerTurnIdentity _identity;
    private readonly Action<ProviderNativeSteerRegistration?> _register;
    private readonly Func<string, Func<bool>, CancellationToken, Task<bool>> _write;
    private readonly CancellationToken _disconnected;
    private Pending? _pending;
    private int _nextId = 19;
    private bool _initialEnded;
    private bool _registered;
    private bool _disposed;

    private sealed class Pending(int id)
    {
        public int Id { get; } = id;
        public bool Committed { get; set; }
        public bool ObservedReplyBoundary { get; set; }
        public TaskCompletionSource<NativeSteerReceipt> Receipt { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public AntigravityPromptFollowUp(ProviderTurnRequest request, string session,
        Func<string, Func<bool>, CancellationToken, Task<bool>> write, CancellationToken disconnected)
    {
        // This synthetic identity is used for local admission only, never as an ACP receipt.
        _identity = new(request.NativeSteerRunId!.Value, session, $"acp-prompt:3:{request.NativeSteerRunId.Value:N}");
        _register = request.RegisterNativeSteer!;
        _write = write;
        _disconnected = disconnected;
        Lease = new(_identity, new ComposerRunningTurn(request.Selection, request.RuntimeMode, request.InteractionMode),
            true, SendAsync, retainCorrelatedReceiptOnTerminal: true);
    }

    private NativeSteerLease Lease { get; }

    public static bool IsSupported(JsonElement initialize)
    {
        var version = initialize.Field("agentInfo").Text("version");
        var match = ReportedVersion().Match(version?.Trim() ?? "");
        return match.Success &&
            int.TryParse(match.Groups[1].Value, out var major) &&
            int.TryParse(match.Groups[2].Value, out var minor) &&
            (major > 1 || major == 1 && minor >= 5);
    }

    public void ObserveInitialTerminal()
    {
        lock (_gate) _initialEnded = true;
        Lease.Retire();
    }

    public void ObserveProgress(JsonElement frame)
    {
        var body = frame.Field("params");
        if (frame.Text("method") != "session/update" ||
            body.Text("sessionId") != _identity.ThreadId ||
            body.Field("update").Text("sessionUpdate") is not ("agent_message_chunk" or "agent_thought_chunk" or "tool_call" or "tool_call_update"))
            return;
        lock (_gate)
        {
            if (_registered || _initialEnded || _disposed) return;
            _registered = true;
            _register(new(_identity, Lease));
        }
    }

    public bool HasCommittedFollowUp
    {
        get { lock (_gate) return _pending is { Committed: true }; }
    }

    public bool ObserveReplyBoundary(JsonElement frame)
    {
        var body = frame.Field("params");
        if (frame.Text("method") != "session/update" || body.Text("sessionId") != _identity.ThreadId ||
            body.Field("update").Text("sessionUpdate") != "usage_update")
            return false;
        lock (_gate)
        {
            if (_pending is not { Committed: true, ObservedReplyBoundary: false } pending) return false;
            pending.ObservedReplyBoundary = true;
            return true;
        }
    }

    public bool ObserveFollowUpResponse(JsonElement frame)
    {
        Pending? pending;
        lock (_gate)
        {
            if (_pending is not { Committed: true } value || !frame.IsResponse(value.Id)) return false;
            pending = value;
            _pending = null;
        }
        var error = frame.Field("error");
        var result = frame.Field("result");
        var session = result.Field("sessionId");
        var authentic = frame.Text("jsonrpc") == "2.0" &&
            (session.ValueKind == JsonValueKind.Undefined ||
                session.ValueKind == JsonValueKind.String && session.GetString() == _identity.ThreadId);
        var accepted = authentic && error.ValueKind == JsonValueKind.Undefined &&
            result.Text("stopReason") == "end_turn";
        var rejected = authentic && result.ValueKind == JsonValueKind.Undefined &&
            error.Field("code").ValueKind == JsonValueKind.Number;
        pending.Receipt.TrySetResult(new(null, Rejected: rejected,
            AcceptedSessionId: accepted ? _identity.ThreadId : null));
        return true;
    }

    private async ValueTask<NativeSteerReceipt> SendAsync(NativeSteerRequest request, CancellationToken ct)
    {
        Pending pending;
        lock (_gate)
        {
            if (_initialEnded || _disposed || _pending is not null || _disconnected.IsCancellationRequested ||
                request.ThreadId != _identity.ThreadId || request.ExpectedTurnId != _identity.NativeTurnId)
                return new(null, Rejected: true);
            pending = _pending = new(++_nextId);
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _disconnected);
        try
        {
            var wire = "{\"jsonrpc\":\"2.0\",\"id\":" + pending.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                ",\"method\":\"session/prompt\",\"params\":{\"sessionId\":" + Quote(_identity.ThreadId) +
                ",\"prompt\":[{\"type\":\"text\",\"text\":" + Quote(request.Text) + "}]}}";
            if (!await _write(wire, () =>
                {
                    lock (_gate)
                    {
                        if (_initialEnded || _disposed || !ReferenceEquals(_pending, pending)) return false;
                        pending.Committed = true;
                        return true;
                    }
                }, linked.Token))
                return new(null, Rejected: true);
            return await pending.Receipt.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && pending.Committed && _disconnected.IsCancellationRequested)
        {
            // The pump may already have the correlated response buffered when EOF is observed.
            return await pending.Receipt.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            // An ambiguous or canceled attempt is never retried. If bytes might
            // have crossed the transport, keep waiting in the actual turn loop.
            lock (_gate)
                if (ReferenceEquals(_pending, pending) && !pending.Committed) _pending = null;
        }
    }

    public void Dispose()
    {
        Pending? pending;
        bool unregister;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            pending = _pending;
            _pending = null;
            unregister = _registered;
        }
        Lease.Retire();
        pending?.Receipt.TrySetResult(new(null));
        if (unregister) _register(null);
    }

    [GeneratedRegex(@"^(?:v|agy_acp_server_)?(\d+)\.(\d+)\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex ReportedVersion();
}
