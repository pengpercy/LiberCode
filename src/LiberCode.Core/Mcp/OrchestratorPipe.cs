using System.IO.Pipes;
using System.Text;

namespace LiberCode.Core.Mcp;

/// <summary>The provider's stdio process forwards to the desktop run that owns its random pipe address.</summary>
public sealed class OrchestratorPipe : IDisposable
{
    private readonly CancellationTokenSource _lifetime;
    private readonly Task _listener;
    public OrchestratorMcpServer Server { get; }
    public string Name { get; } = $"lc-agent-{Guid.NewGuid():N}";

    public OrchestratorPipe(OrchestratorMcpServer server, CancellationToken ct)
    {
        Server = server;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _listener = ListenAsync(server, _lifetime.Token);
    }

    private async Task ListenAsync(OrchestratorMcpServer server, CancellationToken ct)
    {
        var clients = new List<Task>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false); }
                catch { await pipe.DisposeAsync().ConfigureAwait(false); throw; }
                clients.RemoveAll(task => task.IsCompletedSuccessfully);
                clients.Add(ServeAsync(pipe));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { await Task.WhenAll(clients).ConfigureAwait(false); }

        async Task ServeAsync(NamedPipeServerStream pipe)
        {
            await using (pipe.ConfigureAwait(false))
            using (var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true))
            await using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true))
            {
                try { await server.ServeStdioAsync(reader, writer, ct).ConfigureAwait(false); }
                catch (IOException) { }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            }
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _ = _listener.ContinueWith(task =>
        {
            if (task.Exception is { } error) System.Diagnostics.Trace.TraceError("LiberCode orchestration pipe: {0}", error.Message);
            _lifetime.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public static async Task ForwardAsync(string name, Stream stdin, Stream stdout, CancellationToken ct = default)
    {
        if (!name.StartsWith("lc-agent-", StringComparison.Ordinal) || !Guid.TryParseExact(name[9..], "N", out _))
            throw new ArgumentException("An active LiberCode run is required.", nameof(name));
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000, ct).ConfigureAwait(false);
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var send = PumpAsync(stdin, pipe, relay.Token);
        var receive = PumpAsync(pipe, stdout, relay.Token);
        await await Task.WhenAny(send, receive).ConfigureAwait(false);
        // The MCP provider stays connected until its stdio stream closes. Closing the pipe cancels only its outstanding calls.
        relay.Cancel();
    }

    private static async Task PumpAsync(Stream source, Stream destination, CancellationToken ct)
    {
        var buffer = new byte[8192];
        while (await source.ReadAsync(buffer, ct).ConfigureAwait(false) is > 0 and var count)
        {
            await destination.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            await destination.FlushAsync(ct).ConfigureAwait(false);
        }
    }
}
