using System.Text.Json;
using System.Threading.Channels;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public enum ProviderApprovalDecision { AllowOnce, Deny, Cancelled }

public sealed class ProviderApproval
{
    private readonly TaskCompletionSource<ProviderApprovalDecision> _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationToken _lifetime;
    private readonly long _deadline;
    private int _cancelled;

    internal ProviderApproval(string tool, string action, CancellationToken lifetime, TimeSpan timeout)
    {
        Tool = tool;
        Action = action;
        _lifetime = lifetime;
        _deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Tool { get; }
    public string Action { get; }

    public bool TryDecide(ProviderApprovalDecision decision) =>
        !IsCancelled && Environment.TickCount64 < _deadline &&
        (decision is ProviderApprovalDecision.AllowOnce or ProviderApprovalDecision.Deny) &&
        _decision.TrySetResult(decision);

    private bool IsCancelled => _lifetime.IsCancellationRequested || Volatile.Read(ref _cancelled) != 0;

    internal void Cancel()
    {
        Interlocked.Exchange(ref _cancelled, 1);
        _decision.TrySetResult(ProviderApprovalDecision.Cancelled);
    }

    internal async Task<ProviderApprovalDecision> WaitAsync()
    {
        try
        {
            var remaining = Math.Max(0, _deadline - Environment.TickCount64);
            var decision = await _decision.Task.WaitAsync(TimeSpan.FromMilliseconds(remaining), _lifetime);
            return IsCancelled ? ProviderApprovalDecision.Cancelled : decision;
        }
        catch (TimeoutException) { return ProviderApprovalDecision.Cancelled; }
        catch (OperationCanceledException) { return ProviderApprovalDecision.Cancelled; }
        finally { _decision.TrySetResult(ProviderApprovalDecision.Cancelled); }
    }
}

// Each instance belongs to a single native turn. A wire ID is consumed at most once.
internal sealed class ProviderApprovals(CancellationToken lifetime, TimeSpan? timeout = null)
{
    private readonly Dictionary<string, ProviderApproval?> _requests = new(StringComparer.Ordinal);
    private bool _closed;

    public ProviderApproval? Begin(string id, string tool, string action)
    {
        lock (_requests)
        {
            if (_closed || lifetime.IsCancellationRequested || _requests.ContainsKey(id)) return null;
            var approval = new ProviderApproval(tool, action, lifetime, timeout ?? TimeSpan.FromMinutes(2));
            _requests.Add(id, approval);
            return approval;
        }
    }

    public void Close()
    {
        lock (_requests)
        {
            _closed = true;
            foreach (var approval in _requests.Values) approval?.Cancel();
            _requests.Clear();
        }
    }

    public void Cancel(string id)
    {
        lock (_requests)
        {
            if (_requests.TryGetValue(id, out var approval)) approval?.Cancel();
            _requests[id] = null;
        }
    }

    // ACP v2 still sends one cancelled outcome after revocation; do not consume the wire ID.
    internal void Revoke(string? id = null)
    {
        lock (_requests)
        {
            if (id is null)
                foreach (var approval in _requests.Values) approval?.Cancel();
            else if (_requests.TryGetValue(id, out var specific))
                specific?.Cancel();
        }
    }

    public bool CanReply(string id)
    {
        lock (_requests)
            return !lifetime.IsCancellationRequested && _requests.TryGetValue(id, out var approval) && approval is not null;
    }
}

// Keep draining stdout while a request waits for the user. EOF invalidates every pending grant.
internal sealed class ProviderLineReader : IAsyncDisposable
{
    private readonly CancellationTokenSource _lifetime;
    private readonly Task _pump;
    private readonly Channel<string> _lines;

    public ProviderLineReader(StreamReader reader, CancellationToken ct,
        Action<string, ProviderApprovals>? observe = null)
        : this(reader.ReadLineAsync, ct, observe) { }

    internal ProviderLineReader(Func<CancellationToken, ValueTask<string?>> readLine, CancellationToken ct,
        Action<string, ProviderApprovals>? observe = null, int bufferCapacity = 4096)
    {
        _lines = Channel.CreateBounded<string>(new BoundedChannelOptions(bufferCapacity)
        {
            SingleReader = true,
            SingleWriter = true
        });
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Disconnected = _lifetime.Token;
        Approvals = new(Disconnected);
        _pump = PumpAsync(readLine, observe);
    }

    public CancellationToken Disconnected { get; }
    public ProviderApprovals Approvals { get; }

    public async ValueTask<string?> ReadAsync(CancellationToken ct)
    {
        while (await _lines.Reader.WaitToReadAsync(ct))
            if (_lines.Reader.TryRead(out var line)) return line;
        return null;
    }

    private async Task PumpAsync(Func<CancellationToken, ValueTask<string?>> readLine, Action<string, ProviderApprovals>? observe)
    {
        try
        {
            while (await readLine(Disconnected).ConfigureAwait(false) is { } line)
            {
                observe?.Invoke(line, Approvals);
                if (!_lines.Writer.TryWrite(line))
                    throw new IOException("Provider output exceeded the buffer while waiting for the turn.");
            }
            _lifetime.Cancel();
            _lines.Writer.TryComplete();
        }
        catch (OperationCanceledException) when (Disconnected.IsCancellationRequested) { _lines.Writer.TryComplete(); }
        catch (Exception error) { _lines.Writer.TryComplete(error); }
        finally { _lifetime.Cancel(); }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        await _pump.ConfigureAwait(false);
        _lifetime.Dispose();
    }
}

internal static class ProviderWire
{
    internal static async Task<bool> SendApprovalReplyOnceAsync(Func<CancellationToken, Task> send,
        CancellationToken disconnected, CancellationToken cancellationToken, Func<bool>? terminalObserved = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await send(disconnected).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when ((error is IOException or OperationCanceledException) &&
            !cancellationToken.IsCancellationRequested &&
            (disconnected.IsCancellationRequested || terminalObserved?.Invoke() == true))
        {
            // The peer may finish after reading the reply while the host is still flushing.
            // Drain the buffered result without resending the reply.
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    public static string Quote(string value) => JsonSerializer.Serialize(value, LiberCodeJsonContext.Default.String);

    public static JsonElement Parse(string line)
    {
        try { using var doc = JsonDocument.Parse(line); return doc.RootElement.Clone(); }
        catch (JsonException) { return default; }
    }

    public static JsonElement Field(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;

    public static string? Text(this JsonElement value, string key) =>
        value.Field(key) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    public static string? RpcId(this JsonElement value) => FormatRpcId(value.Field("id"));

    public static string? FormatRpcId(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.String => Quote(id.GetString()!),
        JsonValueKind.Number when id.TryGetInt64(out _) => id.GetRawText(),
        _ => null
    };

    public static bool IsResponse(this JsonElement value, int id) =>
        value.Field("id") is { ValueKind: JsonValueKind.Number } rpcId && rpcId.TryGetInt32(out var actual) && actual == id &&
        value.Field("method").ValueKind == JsonValueKind.Undefined;

    public static string Describe(this JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
        ? "" : value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();

    public static async Task SendAsync(StreamWriter writer, string json, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await writer.WriteLineAsync(json.AsMemory(), timeout.Token);
        await writer.FlushAsync(timeout.Token);
    }

    public static string RpcResult(string id, string result) => "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + result + "}";

    public static string RpcUnsupported(string id) => "{\"jsonrpc\":\"2.0\",\"id\":" + id +
        ",\"error\":{\"code\":-32601,\"message\":\"This client does not implement the requested operation\"}}";
}
