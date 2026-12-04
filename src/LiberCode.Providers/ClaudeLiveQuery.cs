using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Providers;

/// <summary>Owned Claude process and reader, with a separate authority lease for each user turn.</summary>
internal sealed class ClaudeLiveQuery : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _stderr;
    private readonly bool _trackLiveState;
    private readonly Action<ClaudeLiveQuery>? _onDispose;
    private Turn? _turn;
    private bool _parked;
    private bool _invalid;
    private bool _backgroundObserved;
    private int _disposed;
    private string? _expectedMcp;

    public Process Process { get; }
    public ProviderLineReader Output { get; }

    public ClaudeLiveQuery(Process process, bool trackLiveState, Action<ClaudeLiveQuery>? onDispose = null)
    {
        Process = process;
        _trackLiveState = trackLiveState;
        _onDispose = onDispose;
        _stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, _lifetime.Token);
        Output = trackLiveState
            ? new ProviderLineReader(new BoundedReader(process.StandardOutput).ReadLineAsync,
                _lifetime.Token, (line, _) => Observe(line), bufferCapacity: 128)
            : new ProviderLineReader(process.StandardOutput, _lifetime.Token, (line, _) => Observe(line));
    }

    internal sealed class Turn(ClaudeTurnInput input, CancellationTokenSource lifetime) : IDisposable
    {
        public ClaudeTurnInput Input { get; } = input;
        public ProviderApprovals Approvals { get; } = new(lifetime.Token);
        public CancellationToken Disconnected => lifetime.Token;
        public bool PromptStarted { get; set; }
        public bool RunningSeen { get; set; }
        public bool IdleSeen { get; set; }
        public bool Warm { get; set; }
        public bool TerminalSeen { get; set; }
        public bool BeforeRunningAmbiguous { get; set; }
        public TaskCompletionSource IdleAfterTerminal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose()
        {
            Approvals.Close();
            lifetime.Dispose();
        }
    }

    public Turn? BeginTurn(ClaudeTurnInput input, CancellationToken caller, bool restored)
    {
        lock (_gate)
        {
            // Cold, one-shot runs can still consume buffered stderr/stdout after native EOF.
            if (_invalid || _turn is not null || restored && (!_parked || Output.Disconnected.IsCancellationRequested)) return null;
            _parked = false;
            return _turn = new(input, CancellationTokenSource.CreateLinkedTokenSource(caller, Output.Disconnected))
            {
                Warm = restored
            };
        }
    }

    public bool CanCheckout()
    {
        lock (_gate)
            return !_invalid && _parked && Volatile.Read(ref _disposed) == 0 &&
                !Output.Disconnected.IsCancellationRequested && !Process.HasExited;
    }

    public bool BeginPrompt(Turn turn)
    {
        lock (_gate)
        {
            if (_invalid || _turn != turn || turn.TerminalSeen) return false;
            turn.PromptStarted = true;
            return true;
        }
    }

    public void ExpectMcp(string? requestId)
    {
        lock (_gate) _expectedMcp = requestId;
    }

    public bool TryPark(Turn turn)
    {
        lock (_gate)
        {
            if (_invalid || _backgroundObserved || turn.BeforeRunningAmbiguous || _turn != turn ||
                !turn.TerminalSeen || !turn.RunningSeen || !turn.IdleSeen ||
                Output.Disconnected.IsCancellationRequested || Process.HasExited) return false;
            _turn = null;
            _parked = true;
            return true;
        }
    }

    private void Observe(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var frame = ProviderWire.Parse(line);
        var type = frame.Text("type");
        var child = frame.Field("parent_tool_use_id").ValueKind == System.Text.Json.JsonValueKind.String;
        var parentState = !child && type == "system" && frame.Text("subtype") == "session_state_changed"
            ? frame.Text("state") : null;
        var expectedMcp = type == "control_response" ? frame.Field("response").Text("request_id") : null;
        var kill = false;
        var dispose = false;
        lock (_gate)
        {
            if (_invalid) return;
            if (_parked)
            {
                if (parentState == "idle") return;
                _invalid = kill = dispose = true;
            }
            else if (_turn is { } turn)
            {
                if (_trackLiveState)
                {
                    if (child || type == "system" && frame.Text("subtype") is
                        "task_started" or "task_updated" or "task_progress" or "task_notification" or "background_tasks_changed")
                        _backgroundObserved = true;
                    if (turn.PromptStarted && !turn.TerminalSeen && parentState == "running")
                    {
                        turn.RunningSeen = true;
                        turn.IdleSeen = false;
                    }
                    if (turn.PromptStarted && turn.RunningSeen && parentState == "idle")
                    {
                        turn.IdleSeen = true;
                        if (turn.TerminalSeen) turn.IdleAfterTerminal.TrySetResult();
                    }
                    // On a warm transport, an unscheduled wake before our next prompt
                    // cannot acquire the new bridge or approval authority. After a
                    // terminal, only the detach reply or a confirmed idle is expected.
                    var unexpectedBeforeRunning = !turn.RunningSeen && parentState is not ("idle" or "running") &&
                        (expectedMcp is null || expectedMcp != _expectedMcp) &&
                        !(type == "system" && frame.Text("subtype") == "init" && !turn.Warm);
                    if (turn.PromptStarted && unexpectedBeforeRunning) turn.BeforeRunningAmbiguous = true;
                    if ((turn.Warm && (!turn.PromptStarted || unexpectedBeforeRunning) || turn.TerminalSeen) &&
                        parentState != "idle" &&
                        (expectedMcp is null || expectedMcp != _expectedMcp))
                    {
                        _invalid = kill = true;
                    }
                }
                if (type == "control_cancel_request" && frame.Text("request_id") is { Length: > 0 } id)
                    turn.Approvals.Cancel(id);
                if (type == "result" && !child)
                {
                    turn.TerminalSeen = true;
                    turn.Input.MarkCompleted();
                    turn.Approvals.Close();
                    if (turn.IdleSeen) turn.IdleAfterTerminal.TrySetResult();
                }
            }
        }
        if (kill) ProviderProcess.Stop(Process);
        if (dispose) _ = Task.Run(async () => await DisposeAsync());
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _invalid = true;
            _turn?.Approvals.Close();
            ProviderProcess.Stop(Process);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _onDispose?.Invoke(this);
        ProviderProcess.Stop(Process);
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await Output.DisposeAsync().ConfigureAwait(false);
        try { await _stderr.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); }
        catch (Exception error) when (error is OperationCanceledException or IOException or TimeoutException) { }
        _lifetime.Dispose();
        Process.Dispose();
    }

    private sealed class BoundedReader(StreamReader reader)
    {
        private const int Limit = 256 * 1024;
        private readonly char[] _buffer = new char[4096];
        private int _offset;
        private int _available;

        public async ValueTask<string?> ReadLineAsync(CancellationToken ct)
        {
            StringBuilder? line = null;
            while (true)
            {
                if (_offset == _available)
                {
                    _available = await reader.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                    _offset = 0;
                    if (_available == 0) return line?.ToString();
                }
                var newline = Array.IndexOf(_buffer, '\n', _offset, _available - _offset);
                var count = (newline < 0 ? _available : newline) - _offset;
                if ((line?.Length ?? 0) + count > Limit)
                    throw new IOException("Claude live-query frame exceeded the configured limit.");
                (line ??= new StringBuilder()).Append(_buffer, _offset, count);
                _offset += count;
                if (newline < 0) continue;
                _offset++;
                return line.ToString();
            }
        }
    }

    internal static string? TryScope(ProcessStartInfo start, ProviderTurnRequest request)
    {
        try { return Scope(start, request); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string Scope(ProcessStartInfo start, ProviderTurnRequest request)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string? value)
        {
            var bytes = Encoding.UTF8.GetBytes(value ?? "");
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        Add(request.ConversationOwnerId);
        Add(request.Selection.InstanceId);
        Add(request.Selection.ModelId);
        Add(request.Selection.Effort);
        Add(request.Selection.ServiceTier);
        Add(request.Selection.Thinking?.ToString());
        Add(request.Selection.Ultracode?.ToString());
        Add(request.Selection.ContextWindow);
        Add(request.RuntimeMode.ToString());
        Add(request.InteractionMode.ToString());
        void Stamp(string path)
        {
            Add(path);
            var file = new FileInfo(path);
            Add(file.Exists ? FormattableString.Invariant($"{file.Length}:{file.LastWriteTimeUtc.Ticks}") : "missing");
        }
        Stamp(start.FileName);
        Add(Path.GetFullPath(start.WorkingDirectory));
        // Only metadata, never provider config contents, paths or credential values in the cache.
        var home = start.Environment.TryGetValue("CLAUDE_CONFIG_DIR", out var custom) ? custom :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        if (!string.IsNullOrWhiteSpace(home))
            Stamp(Path.Combine(home, "settings.json"));
        for (DirectoryInfo? directory = new DirectoryInfo(start.WorkingDirectory); directory is not null; directory = directory.Parent)
        {
            Stamp(Path.Combine(directory.FullName, ".claude", "settings.json"));
            Stamp(Path.Combine(directory.FullName, ".claude", "settings.local.json"));
            Stamp(Path.Combine(directory.FullName, ".mcp.json"));
        }
        foreach (var argument in start.ArgumentList) Add(argument);
        foreach (var (key, value) in start.Environment.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            Add(key);
            Add(value);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

/// <summary>At most one warm child per driver, never owned by multiple owners or turns.</summary>
internal sealed class ClaudeLiveQuerySlot(TimeSpan timeout) : IDisposable
{
    private sealed record Lease(long Generation, string Scope, string Session, ClaudeLiveQuery Query);
    private Lease? _current;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ClaudeLiveQuery, byte> _owned = new();
    private int _disposed;
    private long _generation;

    public long NewTurn() => Interlocked.Increment(ref _generation);

    public void Track(ClaudeLiveQuery query)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _owned.TryAdd(query, 0);
            if (Volatile.Read(ref _disposed) == 0) return;
        }
        query.Stop();
    }

    public void Forget(ClaudeLiveQuery query) => _owned.TryRemove(query, out _);

    public async ValueTask<ClaudeLiveQuery?> TakeAsync(long generation, string? scope, string? session)
    {
        var previous = Interlocked.Exchange(ref _current, null);
        if (previous is null) return null;
        if (scope is not null && generation == Volatile.Read(ref _generation) &&
            previous.Generation == generation - 1 && Volatile.Read(ref _disposed) == 0 &&
            previous.Scope == scope && previous.Session == session && previous.Query.CanCheckout())
            return previous.Query;
        await previous.Query.DisposeAsync();
        return null;
    }

    public async ValueTask StoreAsync(long generation, string scope, string session, ClaudeLiveQuery query)
    {
        if (Volatile.Read(ref _disposed) != 0 || generation != Volatile.Read(ref _generation))
        {
            await query.DisposeAsync();
            return;
        }
        var lease = new Lease(generation, scope, session, query);
        var previous = Interlocked.Exchange(ref _current, lease);
        if (Volatile.Read(ref _disposed) == 0 && generation == Volatile.Read(ref _generation))
            _ = ExpireAsync(lease);
        else if (Interlocked.CompareExchange(ref _current, null, lease) == lease)
            await query.DisposeAsync();
        if (previous is not null) await previous.Query.DisposeAsync();
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        foreach (var query in _owned.Keys) query.Stop();
        Interlocked.Exchange(ref _current, null)?.Query.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private async Task ExpireAsync(Lease lease)
    {
        await Task.Delay(timeout).ConfigureAwait(false);
        if (Interlocked.CompareExchange(ref _current, null, lease) == lease)
            await lease.Query.DisposeAsync().ConfigureAwait(false);
    }
}
