using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace LiberCode.Core.Mcp;

/// <summary>One private MCP client for a loaded native thread; no run's authority survives its lease.</summary>
public sealed class RetainedOrchestratorPipe : IDisposable
{
    private readonly Lock _sync = new();
    private readonly CancellationTokenSource _life = new();
    private readonly Task _listener;
    private readonly bool _communication;
    private Lease? _current;
    private bool _unhealthy, _closed;
    public string Name { get; } = $"lc-agent-{Guid.NewGuid():N}";

    public RetainedOrchestratorPipe(OrchestratorMcpServer server) : this(server, listen: true) { }

    internal RetainedOrchestratorPipe(OrchestratorMcpServer server, bool listen)
    {
        _communication = server.IncludesCommunication;
        if (!listen)
        {
            _listener = Task.CompletedTask;
            return;
        }
        var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _listener = ListenAsync(pipe, _life.Token);
    }

    public bool CanReuse { get { lock (_sync) return !_closed && !_unhealthy && _current is null; } }

    public bool Begin(OrchestratorMcpServer server, CancellationToken ct)
    {
        lock (_sync)
        {
            if (_closed || _unhealthy || _current is not null || server.IncludesCommunication != _communication)
                return false;
            _current = new Lease(server, ct);
            return true;
        }
    }

    // Called only for Codex's authenticated app-server notification with the exact active thread and turn.
    // The corresponding stdio call must match the announced tool and arguments and can claim it only once.
    public void Announce(string id, string name, JsonElement args)
    {
        lock (_sync)
        {
            if (_current is not { } lease || _unhealthy) return;
            if (lease.Seen.Contains(id)) return;
            if (lease.Calls.Count >= 32 || lease.Seen.Count >= 1024)
            {
                _unhealthy = true;
                return;
            }
            lease.Seen.Add(id);
            lease.Calls.Add(id, new Call(name, args));
            lease.Signal();
        }
    }

    public void Complete(string id)
    {
        lock (_sync)
            if (_current is { } lease) lease.Calls.Remove(id);
    }

    public void End()
    {
        Lease? lease;
        lock (_sync)
        {
            lease = _current;
            if (lease is null) return;
            _current = null;
            // Do not lend this connection again if work straddled the terminal boundary.
            if (lease.Pending != 0 || lease.Calls.Count != 0) _unhealthy = true;
        }
        var cancellation = lease.Lifetime.CancelAsync();
        _ = cancellation.ContinueWith(t =>
        {
            _ = t.Exception;
            lease.Lifetime.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task ListenAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true);
                await OrchestratorMcpServer.ServeStdioAsync(reader, writer, HandleAsync, ct).ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            finally { lock (_sync) _unhealthy = true; }
        }
    }

    internal async Task<string?> HandleAsync(string line, CancellationToken ct)
    {
        JsonDocument parsed;
        try { parsed = JsonDocument.Parse(line); }
        catch (JsonException) { return null; }
        using var document = parsed;
        var root = parsed.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String) return null;
        if (method.GetString() != "tools/call") return OrchestratorMcpServer.Describe(root, _communication);
        if (!root.TryGetProperty("id", out var id) || id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number) ||
            !root.TryGetProperty("params", out var parameters) || parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
            return OrchestratorMcpServer.Describe(root);

        parameters.TryGetProperty("arguments", out var args);
        Lease lease;
        lock (_sync)
        {
            if (_current is not { } active || active.Token.IsCancellationRequested || _unhealthy || active.Pending >= 16)
                return OrchestratorMcpServer.Describe(root);
            lease = active;
            lease.Pending++;
        }
        try
        {
            // The stdout notification and the MCP request arrive over independent streams.
            // Wait briefly for the announcement, but never across turns.
            using var match = CancellationTokenSource.CreateLinkedTokenSource(ct, lease.Token);
            match.CancelAfter(TimeSpan.FromSeconds(2));
            while (true)
            {
                Task? wait = null;
                lock (_sync)
                {
                    if (!ReferenceEquals(_current, lease) || _unhealthy || match.IsCancellationRequested)
                        return OrchestratorMcpServer.Describe(root);
                    var call = lease.Calls.Values.FirstOrDefault(call => !call.Claimed && call.Name == name.GetString() &&
                        SameArguments(call.Arguments, args));
                    if (call is null) wait = lease.Changed.Task;
                    else call.Claimed = true;
                }
                if (wait is null) break;
                await wait.WaitAsync(match.Token).ConfigureAwait(false);
            }
            using var dispatch = CancellationTokenSource.CreateLinkedTokenSource(ct, lease.Token);
            return await lease.Server.HandleJsonRpcLineAsync(line, dispatch.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return OrchestratorMcpServer.Describe(root);
        }
        finally { lock (_sync) lease.Pending--; }
    }

    private static bool SameArguments(JsonElement a, JsonElement b)
    {
        static bool Empty(JsonElement value) => value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
            value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any();
        return Empty(a) && Empty(b) ||
            a.ValueKind != JsonValueKind.Undefined && b.ValueKind != JsonValueKind.Undefined && JsonElement.DeepEquals(a, b);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_closed) return;
            _closed = true;
        }
        End();
        _life.Cancel();
        _ = _listener.ContinueWith(t =>
        {
            _ = t.Exception;
            _life.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private sealed class Lease
    {
        public OrchestratorMcpServer Server { get; }
        public CancellationTokenSource Lifetime { get; }
        public CancellationToken Token { get; }
        public Lease(OrchestratorMcpServer server, CancellationToken ct)
        {
            Server = server;
            Lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Token = Lifetime.Token;
        }
        public HashSet<string> Seen { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Call> Calls { get; } = new(StringComparer.Ordinal);
        public TaskCompletionSource Changed { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Pending { get; set; }
        public void Signal()
        {
            var previous = Changed;
            Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }

    private sealed record Call(string Name, JsonElement Arguments)
    {
        public bool Claimed { get; set; }
    }
}
