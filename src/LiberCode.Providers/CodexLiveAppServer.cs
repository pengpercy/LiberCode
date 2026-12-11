using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Mcp;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed partial class CodexCliDriver : IDisposable
{
    // T3's pinned native-turn recordings verify the scoped config and unload shape
    // on this stable version. An unrecognized CLI stays on the independent route.
    private static readonly Version FirstVerifiedScopedVersion = new(0, 156, 1);
    // Match T3's default idle lifetime for resumable runtimes. Time spent
    // handling a turn is not idle and does not by itself retire the process.
    private readonly TimeSpan _liveIdleLimit;
    private readonly Lock _liveSync = new();
    private readonly HashSet<CodexLiveConnection> _liveActive = [];
    private readonly Dictionary<string, long> _instanceGenerations = new(StringComparer.Ordinal);
    private const int MaxNativeOwnerBindings = 1024;
    private readonly HashSet<string> _liveOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NativeOwner> _nativeOwners = new(StringComparer.Ordinal);
    private readonly Queue<string> _nativeOwnerOrder = [];
    private IdleCodexLiveConnection? _liveIdle;
    private const int MaxLoadedIdle = 4;
    private readonly Dictionary<string, IdleCodexLiveConnection> _loadedIdle = new(StringComparer.Ordinal);
    private bool _liveClosed;

    public void Dispose()
    {
        CodexLiveConnection[] active;
        IdleCodexLiveConnection[] idle;
        lock (_liveSync)
        {
            if (_liveClosed) return;
            _liveClosed = true;
            active = _liveActive.ToArray();
            idle = _loadedIdle.Values.Append(TakeIdleLocked()).OfType<IdleCodexLiveConnection>().ToArray();
            _loadedIdle.Clear();
            foreach (var item in idle) item.Timer?.Dispose();
            _nativeOwners.Clear();
            _nativeOwnerOrder.Clear();
        }
        foreach (var connection in active) connection.Stop();
        foreach (var item in idle)
        {
            item.Connection.Stop();
            _ = item.Connection.DisposeAsync().AsTask();
        }
    }

    private bool EnterLiveOwner(string instanceId, string? owner, out long generation)
    {
        lock (_liveSync)
        {
            ObjectDisposedException.ThrowIf(_liveClosed, this);
            generation = _instanceGenerations.GetValueOrDefault(instanceId);
            return owner is null || _liveOwners.Add(owner);
        }
    }

    private bool IsCurrentInstanceGeneration(string instanceId, long generation)
    {
        lock (_liveSync)
            return !_liveClosed && _instanceGenerations.GetValueOrDefault(instanceId) == generation;
    }

    private void RequireCurrentInstanceGenerationLocked(string instanceId, long generation)
    {
        if (_instanceGenerations.GetValueOrDefault(instanceId) != generation)
            throw new InvalidOperationException("提供方实例已退役，未启动旧请求。");
    }

    private void LeaveLiveOwner(string? owner)
    {
        if (owner is null) return;
        lock (_liveSync) _liveOwners.Remove(owner);
    }

    private bool ClaimNativeOwner(ProviderTurnRequest request, string nativeId, long generation, bool requireUnbound = false)
    {
        // Admission from desktop already checks the stored authorized checkpoint.
        // This additional bounded connection-owner record catches known local
        // native IDs even if their process was retired or an app owner switched.
        if (request.Launch?.Remote is not null ||
            request.ConversationOwnerId is not { Length: > 0 } owner ||
            request.CodexThreadReuseScope is not { Length: > 0 })
            return true;

        var account = NativeAccountBoundary(request);
        if (account is null) return false;
        lock (_liveSync)
        {
            ObjectDisposedException.ThrowIf(_liveClosed, this);
            if (_instanceGenerations.GetValueOrDefault(request.Selection.InstanceId) != generation) return false;
            if (_nativeOwners.TryGetValue(nativeId, out var binding))
                return !requireUnbound && binding.Owner == owner && binding.Account == account;
            if (_nativeOwners.Count >= MaxNativeOwnerBindings)
                _nativeOwners.Remove(_nativeOwnerOrder.Dequeue());
            _nativeOwners.Add(nativeId, new(owner, account));
            _nativeOwnerOrder.Enqueue(nativeId);
            return true;
        }
    }

    private static string? NativeAccountBoundary(ProviderTurnRequest request)
    {
        // Include the same effective auth overrides a child inherits, not the raw
        // credential file. A deliberate alternate instance may continue a native
        // thread only when it resolves to the same account boundary.
        var launch = request.Launch;
        if (launch is null) return request.CodexThreadReuseScope;
        try
        {
            string? Value(string key) => launch.Environment.TryGetValue(key, out var configured)
                ? configured : Environment.GetEnvironmentVariable(key);
            var configuredHome = Value("CODEX_HOME");
            var userHome = Value(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME");
            if (string.IsNullOrWhiteSpace(userHome))
                userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var directory = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredHome) ? Path.Combine(userHome, ".codex") :
                configuredHome, request.WorkingDirectory);
            var managed = request.Configuration?.LoginMethod == "managed";
            var epoch = ProviderSetup.CodexManagedAuthEpoch(managed ? directory : null);
            if (epoch is null) return null;
            var home = new DirectoryInfo(directory);
            var canonical = home.Exists ? home.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? home.FullName : home.FullName;
            var raw = string.Join('\0', canonical, request.Configuration?.LoginMethod ?? "",
                managed ? request.Configuration?.CredentialProfileId ?? "" : "", epoch.Value.ToString(CultureInfo.InvariantCulture),
                Value("OPENAI_API_KEY"), Value("OPENAI_BASE_URL"), Value("CODEX_API_KEY"), Value("CODEX_API_BASE_URL"),
                request.Configuration?.ServerUrl ?? "");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return request.CodexThreadReuseScope;
        }
    }

    private async ValueTask<CodexLiveConnection> RentLiveAsync(ProcessStartInfo start, string? scope,
        string instanceId, long generation, string? owner, string? nativeId, bool local, CancellationToken ct, bool requireFresh = false)
    {
        IdleCodexLiveConnection? old = null;
        try
        {
            lock (_liveSync)
            {
                ObjectDisposedException.ThrowIf(_liveClosed, this);
                ct.ThrowIfCancellationRequested();
                RequireCurrentInstanceGenerationLocked(instanceId, generation);
                if (scope is not null && owner is not null && _loadedIdle.Remove(owner, out var loaded))
                {
                    loaded.Timer?.Dispose();
                    old = loaded;
                }
                // A different conversation with a different launch scope cannot
                // use this slot. Keep the parked process until that turn proves
                // it has a replacement, without relaxing any reuse boundary.
                else if (scope is not null && _liveIdle is { } parked &&
                    (parked.Scope == scope || parked.Owner == owner))
                    old = TakeIdleLocked();
                if (!requireFresh && old is not null && Stopwatch.GetElapsedTime(old.IdleSince) < _liveIdleLimit &&
                    old.Scope == scope && old.Connection.InstanceId == instanceId &&
                    old.Connection.InstanceGeneration == generation && old.Connection.CanReuse &&
                    (old.Proof != NativeLoadSettlement.Retained || old.Connection.IsThreadLoaded(nativeId)) &&
                    (old.Owner == owner ? old.NativeId == nativeId :
                        owner is not null && old.Proof == NativeLoadSettlement.Closed && old.NativeId != nativeId))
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
                if (_afterParkedDisposal is not null)
                    await _afterParkedDisposal(ct).ConfigureAwait(false);
            }
            lock (_liveSync)
            {
                ObjectDisposedException.ThrowIf(_liveClosed, this);
                ct.ThrowIfCancellationRequested();
                RequireCurrentInstanceGenerationLocked(instanceId, generation);
                var connection = new CodexLiveConnection(start, local, scope is not null, instanceId, generation);
                _liveActive.Add(connection);
                return connection;
            }
        }
        finally
        {
            if (old is not null) await old.Connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async ValueTask ReleaseLiveAsync(CodexLiveConnection connection, string? scope, string? owner,
        string? settledNativeId, NativeLoadSettlement proof)
    {
        IdleCodexLiveConnection? evicted = null;
        lock (_liveSync)
        {
            _liveActive.Remove(connection);
            if (!_liveClosed && !connection.Retired &&
                _instanceGenerations.GetValueOrDefault(connection.InstanceId) == connection.InstanceGeneration &&
                scope is not null && owner is not null && settledNativeId is not null &&
                proof != NativeLoadSettlement.None && connection.CanReuse)
            {
                var idle = new IdleCodexLiveConnection(scope, owner, settledNativeId, proof, connection);
                if (proof == NativeLoadSettlement.Retained)
                {
                    if (_loadedIdle.Remove(owner, out var prior)) evicted = prior;
                    else if (_loadedIdle.Count == MaxLoadedIdle)
                    {
                        evicted = _loadedIdle.Values.MinBy(item => item.IdleSince)!;
                        _loadedIdle.Remove(evicted.Owner);
                    }
                    _loadedIdle.Add(owner, idle);
                }
                else
                {
                    evicted = TakeIdleLocked();
                }
                evicted?.Timer?.Dispose();
                evicted?.Connection.Stop();
                idle.Timer = new Timer(_ => ExpireLive(idle), null, _liveIdleLimit, Timeout.InfiniteTimeSpan);
                if (proof != NativeLoadSettlement.Retained) _liveIdle = idle;
                connection = null!; // Ownership transferred to the idle slot.
            }
        }
        if (evicted is not null) await evicted.Connection.DisposeAsync().ConfigureAwait(false);
        if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask<int> RetireParkedProviderInstanceAsync(string instanceId)
    {
        IdleCodexLiveConnection[] retired;
        lock (_liveSync)
        {
            _instanceGenerations[instanceId] = checked(_instanceGenerations.GetValueOrDefault(instanceId) + 1);
            foreach (var current in _liveActive)
                if (current.InstanceId == instanceId) current.Retired = true;
            retired = DetachParkedForProviderInstance(_loadedIdle, ref _liveIdle, instanceId, item => item.Connection.InstanceId);
            foreach (var item in retired) item.Timer?.Dispose();
        }

        var failures = 0;
        foreach (var item in retired)
        {
            try { await item.Connection.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { failures++; }
        }
        return failures;
    }

    // Caller holds the same lock used for rent, park and idle expiry.
    internal static T[] DetachParkedForProviderInstance<T>(Dictionary<string, T> loadedIdle, ref T? parked,
        string instanceId, Func<T, string> instanceIdOf) where T : class
    {
        var retired = new List<T>();
        foreach (var (owner, item) in loadedIdle.ToArray())
        {
            if (instanceIdOf(item) != instanceId) continue;
            loadedIdle.Remove(owner);
            retired.Add(item);
        }
        if (parked is { } other && instanceIdOf(other) == instanceId)
        {
            parked = null;
            retired.Add(other);
        }
        return retired.ToArray();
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
            if (idle.Proof == NativeLoadSettlement.Retained)
            {
                if (!ReferenceEquals(_loadedIdle.GetValueOrDefault(idle.Owner), idle)) return;
                _loadedIdle.Remove(idle.Owner);
                idle.Timer?.Dispose();
            }
            else
            {
                if (!ReferenceEquals(_liveIdle, idle)) return;
                TakeIdleLocked();
            }
            idle.Connection.Stop();
        }
        _ = idle.Connection.DisposeAsync().AsTask();
    }

    private static async Task<NativeLoadSettlement> TryUnloadCodexThreadAsync(CodexLiveConnection connection, string threadId,
        CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(1500));
        var token = deadline.Token;
        var requestId = connection.RequestId();
        try
        {
            await connection.SendSerializedAsync(Request(requestId, "thread/unsubscribe",
                "{\"threadId\":" + Quote(threadId) + "}"), token);
            var acknowledged = false;
            var closed = false;
            while (await connection.Output.ReadAsync(token) is { } line)
            {
                var frame = Parse(line);
                if (frame.IsResponse(requestId))
                {
                    if (frame.Field("error").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) return NativeLoadSettlement.None;
                    var status = frame.Field("result").Text("status");
                    if (status == "notLoaded") return NativeLoadSettlement.AlreadyAbsent;
                    if (status != "unsubscribed") return NativeLoadSettlement.None;
                    acknowledged = true;
                }
                else if (frame.Text("method") == "thread/closed" && frame.Field("params").Text("threadId") == threadId)
                    closed = true;
                else if (frame.RpcId() is not null && frame.Text("method") is not null)
                    return NativeLoadSettlement.None; // Unexpected authorization request after terminal completion.

                if (acknowledged && closed) return NativeLoadSettlement.Closed;
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException) { }
        return NativeLoadSettlement.None;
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

    private readonly record struct NativeOwner(string Owner, string Account);
    private enum NativeLoadSettlement { None, AlreadyAbsent, Closed, Retained }

    private sealed class IdleCodexLiveConnection(string scope, string owner, string nativeId,
        NativeLoadSettlement proof, CodexLiveConnection connection)
    {
        public long IdleSince { get; } = Stopwatch.GetTimestamp();
        public string Scope { get; } = scope;
        public string Owner { get; } = owner;
        public string NativeId { get; } = nativeId;
        public NativeLoadSettlement Proof { get; } = proof;
        public CodexLiveConnection Connection { get; } = connection;
        public Timer? Timer { get; set; }
    }

    private sealed class CodexLiveConnection : IAsyncDisposable
    {
        private readonly CancellationTokenSource _life = new();
        private Action<string>? _observer;
        private int _disposed;
        private int _requestId;
        private string? _loadedThread;
        public RetainedOrchestratorPipe? Bridge { get; set; }
        public string InstanceId { get; }
        public long InstanceGeneration { get; }
        // Accessed only while the owning driver's pool lock is held.
        public bool Retired { get; set; }

        public void MarkLoaded(string id) => Volatile.Write(ref _loadedThread, id);
        public bool IsThreadLoaded(string? id) => id is not null && Volatile.Read(ref _loadedThread) == id &&
            Bridge?.CanReuse == true;


        public CodexLiveConnection(ProcessStartInfo start, bool local, bool scoped, string instanceId, long instanceGeneration)
        {
            InstanceId = instanceId;
            InstanceGeneration = instanceGeneration;
            (Process, Error) = CodexProcessSession.Start(start, local, _life.Token,
                environmentPrepared: scoped, discardStandardError: scoped);
            Action<string, ProviderApprovals> observe = (line, _) =>
            {
                if (line.Contains("thread/closed", StringComparison.Ordinal))
                {
                    var frame = Parse(line);
                    var loaded = Volatile.Read(ref _loadedThread);
                    if (loaded is not null && frame.Text("method") == "thread/closed" &&
                        frame.Field("params").Text("threadId") == loaded)
                        Interlocked.CompareExchange(ref _loadedThread, null, loaded);
                }
                Volatile.Read(ref _observer)?.Invoke(line);
            };
            Output = scoped
                ? new ProviderLineReader(new ProviderStartupFrameReader(Process.StandardOutput, 512 * 1024).ReadStartupLineAsync,
                    _life.Token, observe, bufferCapacity: 64)
                : new ProviderLineReader(Process.StandardOutput, _life.Token, observe);
        }

        public Process Process { get; }
        public ProviderLineReader Output { get; }
        public Task<string> Error { get; }
        public bool Initialized { get; set; }
        public bool CanReuse => Initialized && !Process.HasExited && !Output.Disconnected.IsCancellationRequested;
        public SemaphoreSlim Writes { get; } = new(1, 1);
        public int RequestId() => Interlocked.Increment(ref _requestId);

        public async Task SendSerializedAsync(string frame, CancellationToken ct)
        {
            await Writes.WaitAsync(ct).ConfigureAwait(false);
            try { await SendAsync(Process.StandardInput, frame, ct).ConfigureAwait(false); }
            finally { Writes.Release(); }
        }

        public void Observe(Action<string>? observer) => Volatile.Write(ref _observer, observer);
        public void Stop() => ProviderProcess.Stop(Process);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Observe(null);
            Bridge?.Dispose();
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
