using System.Diagnostics;
using System.Text.Json;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed partial class CodexCliDriver : IDisposable
{
    // T3's pinned native-turn recordings verify the scoped config and unload shape
    // on this stable version. An unrecognized CLI stays on the independent route.
    private static readonly Version FirstVerifiedScopedVersion = new(0, 156, 1);
    private static readonly TimeSpan LiveIdleLimit = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan LiveAgeLimit = TimeSpan.FromMinutes(2);
    private readonly Lock _liveSync = new();
    private readonly HashSet<CodexLiveConnection> _liveActive = [];
    private readonly HashSet<string> _liveOwners = new(StringComparer.Ordinal);
    private IdleCodexLiveConnection? _liveIdle;
    private bool _liveClosed;

    public void Dispose()
    {
        CodexLiveConnection[] active;
        IdleCodexLiveConnection? idle;
        lock (_liveSync)
        {
            if (_liveClosed) return;
            _liveClosed = true;
            active = _liveActive.ToArray();
            idle = TakeIdleLocked();
        }
        foreach (var connection in active) connection.Stop();
        if (idle is not null)
        {
            idle.Connection.Stop();
            _ = idle.Connection.DisposeAsync().AsTask();
        }
    }

    private bool EnterLiveOwner(string? owner)
    {
        lock (_liveSync)
        {
            ObjectDisposedException.ThrowIf(_liveClosed, this);
            return owner is null || _liveOwners.Add(owner);
        }
    }

    private void LeaveLiveOwner(string? owner)
    {
        if (owner is null) return;
        lock (_liveSync) _liveOwners.Remove(owner);
    }

    private async ValueTask<CodexLiveConnection> RentLiveAsync(ProcessStartInfo start, string? scope,
        string? nativeId, bool local, CancellationToken ct)
    {
        IdleCodexLiveConnection? old = null;
        try
        {
            lock (_liveSync)
            {
                ObjectDisposedException.ThrowIf(_liveClosed, this);
                ct.ThrowIfCancellationRequested();
                if (scope is not null) old = TakeIdleLocked();
                if (old is not null && old.Scope == scope && old.NativeId == nativeId && old.Connection.CanReuse)
                {
                    _liveActive.Add(old.Connection);
                    var warm = old.Connection;
                    old = null;
                    return warm;
                }
                old?.Connection.Stop();
            }
            if (old is not null)
            {
                await old.Connection.DisposeAsync().ConfigureAwait(false);
                old = null;
            }
            lock (_liveSync)
            {
                ObjectDisposedException.ThrowIf(_liveClosed, this);
                ct.ThrowIfCancellationRequested();
                var connection = new CodexLiveConnection(start, local, scope is not null);
                _liveActive.Add(connection);
                return connection;
            }
        }
        finally
        {
            if (old is not null) await old.Connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async ValueTask ReleaseLiveAsync(CodexLiveConnection connection, string? scope, string? unloadedNativeId)
    {
        IdleCodexLiveConnection? evicted = null;
        lock (_liveSync)
        {
            _liveActive.Remove(connection);
            if (!_liveClosed && scope is not null && unloadedNativeId is not null && connection.CanReuse)
            {
                var remaining = LiveAgeLimit - Stopwatch.GetElapsedTime(connection.Opened);
                if (remaining > TimeSpan.Zero)
                {
                    var timeout = remaining < LiveIdleLimit ? remaining : LiveIdleLimit;
                    evicted = TakeIdleLocked();
                    evicted?.Connection.Stop();
                    var idle = new IdleCodexLiveConnection(scope, unloadedNativeId, connection);
                    idle.Timer = new Timer(_ => ExpireLive(idle), null, timeout, Timeout.InfiniteTimeSpan);
                    _liveIdle = idle;
                    connection = null!; // Ownership transferred to the idle slot.
                }
            }
        }
        if (evicted is not null) await evicted.Connection.DisposeAsync().ConfigureAwait(false);
        if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false);
    }

    private IdleCodexLiveConnection? TakeIdleLocked()
    {
        var idle = _liveIdle;
        _liveIdle = null;
        idle?.Timer?.Dispose();
        return idle;
    }

    private void ExpireLive(IdleCodexLiveConnection idle)
    {
        lock (_liveSync)
        {
            if (!ReferenceEquals(_liveIdle, idle)) return;
            TakeIdleLocked();
            idle.Connection.Stop();
        }
        _ = idle.Connection.DisposeAsync().AsTask();
    }

    private static async Task<bool> TryUnloadCodexThreadAsync(CodexLiveConnection connection, string threadId,
        CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(1500));
        var token = deadline.Token;
        var requestId = connection.RequestId();
        try
        {
            await SendAsync(connection.Process.StandardInput, Request(requestId, "thread/unsubscribe",
                "{\"threadId\":" + Quote(threadId) + "}"), token);
            var acknowledged = false;
            var closed = false;
            while (await connection.Output.ReadAsync(token) is { } line)
            {
                var frame = Parse(line);
                if (frame.IsResponse(requestId))
                {
                    if (frame.Field("error").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) return false;
                    var status = frame.Field("result").Text("status");
                    if (status == "notLoaded") return true;
                    if (status != "unsubscribed") return false;
                    acknowledged = true;
                }
                else if (frame.Text("method") == "thread/closed" && frame.Field("params").Text("threadId") == threadId)
                    closed = true;
                else if (frame.RpcId() is not null && frame.Text("method") is not null)
                    return false; // Unexpected authorization request after terminal completion.

                if (acknowledged && closed) return true;
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException) { }
        return false;
    }

    internal static bool SupportsScopedCodexTurns(JsonElement initialized)
    {
        var userAgent = initialized.Text("userAgent");
        if (userAgent is null) return false;
        var first = userAgent.AsSpan().Trim();
        var space = first.IndexOf(' ');
        if (space >= 0) first = first[..space];
        var slash = first.IndexOf('/');
        return slash > 0 && Version.TryParse(first[(slash + 1)..], out var version) &&
            version.Build >= 0 && version >= FirstVerifiedScopedVersion;
    }

    private sealed class CodexScopedAppServerUnavailableException : Exception;

    private sealed class IdleCodexLiveConnection(string scope, string nativeId, CodexLiveConnection connection)
    {
        public string Scope { get; } = scope;
        public string NativeId { get; } = nativeId;
        public CodexLiveConnection Connection { get; } = connection;
        public Timer? Timer { get; set; }
    }

    private sealed class CodexLiveConnection : IAsyncDisposable
    {
        private readonly CancellationTokenSource _life = new();
        private Action<string>? _observer;
        private int _disposed;
        private int _requestId;

        public CodexLiveConnection(ProcessStartInfo start, bool local, bool scoped)
        {
            (Process, Error) = CodexProcessSession.Start(start, local, _life.Token,
                environmentPrepared: scoped, discardStandardError: scoped);
            Action<string, ProviderApprovals> observe = (line, _) => Volatile.Read(ref _observer)?.Invoke(line);
            Output = scoped
                ? new ProviderLineReader(new ProviderStartupFrameReader(Process.StandardOutput, 512 * 1024).ReadStartupLineAsync,
                    _life.Token, observe, bufferCapacity: 64)
                : new ProviderLineReader(Process.StandardOutput, _life.Token, observe);
        }

        public Process Process { get; }
        public ProviderLineReader Output { get; }
        public Task<string> Error { get; }
        public long Opened { get; } = Stopwatch.GetTimestamp();
        public bool Initialized { get; set; }
        public bool CanReuse => Initialized && !Process.HasExited && !Output.Disconnected.IsCancellationRequested &&
            Stopwatch.GetElapsedTime(Opened) < LiveAgeLimit;
        public int RequestId() => ++_requestId;
        public void Observe(Action<string>? observer) => Volatile.Write(ref _observer, observer);
        public void Stop() => ProviderProcess.Stop(Process);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Observe(null);
            Stop();
            await _life.CancelAsync().ConfigureAwait(false);
            try { await Output.DisposeAsync().ConfigureAwait(false); }
            finally
            {
                _ = Error.Exception;
                Process.Dispose();
                _life.Dispose();
            }
        }
    }
}
