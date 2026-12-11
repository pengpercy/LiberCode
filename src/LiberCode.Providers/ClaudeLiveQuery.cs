using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Providers;

/// <summary>Owned Claude process and reader, with a separate authority lease for each user turn.</summary>
internal sealed class ClaudeLiveQuery : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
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
    private string? _expectedTitleSync;
    private string? _parkedSession;
    private long _turnSequence;
    private readonly Dictionary<string, long> _observedApprovals = new(StringComparer.Ordinal);
    private const int MaxRememberedApprovalIds = 4096;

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

    internal sealed class Turn(ClaudeTurnInput input, CancellationTokenSource lifetime, long sequence, string? expectedSession) : IDisposable
    {
        public ClaudeTurnInput Input { get; } = input;
        public long Sequence { get; } = sequence;
        public string? NativeSessionId { get; set; } = expectedSession;
        public ProviderApprovals Approvals { get; } = new(lifetime.Token);
        public CancellationToken Disconnected => lifetime.Token;
        public ClaudeNativeSteer? Steer { get; set; }
        public bool PromptStarted { get; set; }
        public bool RunningSeen { get; set; }
        public bool IdleSeen { get; set; }
        public bool Warm { get; set; }
        public bool TerminalSeen { get; set; }
        public bool BeforeRunningAmbiguous { get; set; }
        public TaskCompletionSource IdleAfterTerminal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose()
        {
            Steer?.Retire();
            Approvals.Close();
            lifetime.Dispose();
        }
    }

    public Turn? BeginTurn(ClaudeTurnInput input, CancellationToken caller, bool restored, string? expectedSession)
    {
        lock (_gate)
        {
            // Cold, one-shot runs can still consume buffered stderr/stdout after native EOF.
            if (_invalid || _turn is not null || restored && (!_parked || Output.Disconnected.IsCancellationRequested)) return null;
            _parked = false;
            _parkedSession = null;
            _expectedTitleSync = null;
            return _turn = new(input, CancellationTokenSource.CreateLinkedTokenSource(caller, Output.Disconnected), ++_turnSequence,
                _trackLiveState ? expectedSession : null)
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

    public bool ConfirmSession(Turn turn, string? session)
    {
        lock (_gate)
        {
            if (_invalid || _turn != turn) return false;
            if ((!_trackLiveState && turn.Steer is null) || session is null) return true;
            if (turn.NativeSessionId is { } expected && expected != session) return false;
            turn.NativeSessionId = session;
            return true;
        }
    }

    public bool CanDispatch(Turn turn)
    {
        // Buffered output is ordered. If a valid root terminal was already
        // observed, a later bad frame may close the transport but not undo it.
        lock (_gate) return _turn == turn && (!_invalid || turn.TerminalSeen);
    }

    public bool CanGrant(Turn turn)
    {
        lock (_gate) return !_invalid && _turn == turn && !turn.TerminalSeen;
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

    public void ExpectTitleSync(Turn turn, string requestId)
    {
        lock (_gate)
            if (!_invalid && _turn == turn && !turn.PromptStarted) _expectedTitleSync = requestId;
    }

    public bool TryPark(Turn turn)
    {
        lock (_gate)
        {
            if (_invalid || _backgroundObserved || turn.BeforeRunningAmbiguous || _turn != turn ||
                !turn.TerminalSeen || !turn.RunningSeen || !turn.IdleSeen ||
                Output.Disconnected.IsCancellationRequested || Process.HasExited) return false;
            if (turn.NativeSessionId is null) return false;
            _parkedSession = turn.NativeSessionId;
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
        var nativeSession = child ? null : frame.Text("session_id");
        var kill = false;
        var dispose = false;
        lock (_gate)
        {
            if (_invalid) return;
            if (_parked)
            {
                if (parentState == "idle" && (nativeSession is null || nativeSession == _parkedSession)) return;
                _invalid = kill = dispose = true;
            }
            else if (_turn is { } turn)
            {
                if (_trackLiveState)
                {
                    // A frame already tagged for another native session must never
                    // consume the active turn or its approvals. Check before publishing.
                    if (nativeSession is not null && turn.NativeSessionId is { } expectedSession && nativeSession != expectedSession)
                        _invalid = kill = true;
                    else if (type == "system" && frame.Text("subtype") == "init" &&
                        ProviderOrchestrationEvents.IsSessionId(nativeSession))
                        turn.NativeSessionId = nativeSession;

                    // The CLI can omit a native session on can_use_tool. A request ID
                    // seen on an earlier turn must never acquire a new approval lease.
                    if (type == "control_request" &&
                        frame.Field("request").Text("subtype") == "can_use_tool" &&
                        frame.Text("request_id") is { Length: > 0 } approvalId)
                    {
                        if (approvalId.Length > 512 || (_observedApprovals.TryGetValue(approvalId, out var prior)
                            ? prior != turn.Sequence : _observedApprovals.Count >= MaxRememberedApprovalIds))
                            _invalid = kill = true;
                        else
                            _observedApprovals.TryAdd(approvalId, turn.Sequence);
                    }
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
                    var correlatedControl = expectedMcp is not null &&
                        (expectedMcp == _expectedMcp || expectedMcp == _expectedTitleSync);
                    var unexpectedBeforeRunning = !turn.RunningSeen && parentState is not ("idle" or "running") &&
                        !correlatedControl &&
                        !(type == "system" && frame.Text("subtype") == "init" && !turn.Warm);
                    if (turn.PromptStarted && unexpectedBeforeRunning) turn.BeforeRunningAmbiguous = true;
                    if ((turn.Warm && (!turn.PromptStarted || unexpectedBeforeRunning) || turn.TerminalSeen) &&
                        parentState != "idle" &&
                        !correlatedControl)
                    {
                        _invalid = kill = true;
                    }
                }
                if (!_trackLiveState && turn.Steer is not null && nativeSession is not null)
                {
                    if (turn.NativeSessionId is { } bound && nativeSession != bound)
                        _invalid = kill = true;
                    else if (type == "system" && frame.Text("subtype") == "init" &&
                        ProviderOrchestrationEvents.IsSessionId(nativeSession))
                        turn.NativeSessionId = nativeSession;
                }
                if (kill)
                {
                    turn.Steer?.Retire();
                    turn.Approvals.Close();
                }
                if (!kill && type == "control_cancel_request" && frame.Text("request_id") is { Length: > 0 } id)
                    turn.Approvals.Cancel(id);
                var held = !kill && turn.PromptStarted && turn.Steer?.Observe(line, frame, child, turn.NativeSessionId) == true;
                if (!kill && !held && type == "result" && !child)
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

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate) return new(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        Volatile.Write(ref _disposed, 1);
        try
        {
            ProviderProcess.Stop(Process);
            await _lifetime.CancelAsync().ConfigureAwait(false);
            await Output.DisposeAsync().ConfigureAwait(false);
            try { await _stderr.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); }
            catch (Exception error) when (error is OperationCanceledException or IOException or TimeoutException) { }
        }
        finally
        {
            _lifetime.Dispose();
            Process.Dispose();
            _onDispose?.Invoke(this);
        }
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

/// <summary>Keep one parked process per conversation, within a bounded driver-wide cache.</summary>
internal sealed class ClaudeLiveQuerySlot(TimeSpan timeout) : IDisposable
{
    private const int MaximumParked = 4;
    private sealed record Lease(long Order, string Scope, string Session, ClaudeLiveQuery Query);
    internal sealed record Ticket(string? Owner, long Generation, bool Blocked = false);
    private sealed class Slot
    {
        public long Generation;
        public int Active;
        public string? ActiveSession;
        public Lease? Parked;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ClaudeLiveQuery, byte> _owned = new();
    private int _disposed;
    private long _order;
    private long _generation;

    public Ticket NewTurn(string? owner)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(owner)) return new(null, 0);
            if (!_slots.TryGetValue(owner, out var slot)) _slots.Add(owner, slot = new());
            if (slot.Active != 0) return new(null, 0, Blocked: true);
            slot.Active++;
            slot.Generation = ++_generation;
            return new(owner, slot.Generation);
        }
    }

    public void EndTurn(Ticket ticket)
    {
        lock (_gate)
        {
            if (ticket.Owner is not { } owner || !_slots.TryGetValue(owner, out var slot)) return;
            slot.Active--;
            slot.ActiveSession = null;
            RemoveUnused(owner, slot);
        }
    }

    public async ValueTask<bool> TryClaimSessionAsync(Ticket ticket, string? session)
    {
        if (session is null || ticket.Owner is not { } owner) return true;
        Lease? foreignParked = null;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || !_slots.TryGetValue(owner, out var slot) ||
                slot.Generation != ticket.Generation || slot.ActiveSession is { } existing && existing != session)
                return false;
            if (_slots.Any(pair => pair.Key != owner && pair.Value.ActiveSession == session))
                return false;
            var foreign = _slots.FirstOrDefault(pair => pair.Key != owner && pair.Value.Parked?.Session == session);
            if (foreign.Key is not null)
            {
                foreignParked = foreign.Value.Parked;
                foreign.Value.Parked = null;
                RemoveUnused(foreign.Key, foreign.Value);
            }
            slot.ActiveSession = session;
        }
        // Never pass another conversation's process to this one, even for an
        // explicit resume of the identical native session file.
        if (foreignParked is not null) await foreignParked.Query.DisposeAsync().ConfigureAwait(false);
        return true;
    }

    public void Track(ClaudeLiveQuery query)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _owned.TryAdd(query, 0);
            if (Volatile.Read(ref _disposed) == 0) return;
        }
        query.Stop();
    }

    public void Forget(ClaudeLiveQuery query)
    {
        _owned.TryRemove(query, out _);
        lock (_gate)
        {
            // A parked query may close itself if it sees an unowned wake.
            var parked = _slots.FirstOrDefault(pair => pair.Value.Parked?.Query == query);
            if (parked.Key is null) return;
            parked.Value.Parked = null;
            RemoveUnused(parked.Key, parked.Value);
        }
    }

    public async ValueTask<ClaudeLiveQuery?> TakeAsync(Ticket ticket, string? scope, string? session)
    {
        Lease? previous = null;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) == 0 && ticket.Owner is { } owner &&
                _slots.TryGetValue(owner, out var slot) && slot.Generation == ticket.Generation)
            {
                previous = slot.Parked;
                slot.Parked = null;
            }
        }
        if (previous is null) return null;
        if (scope is not null && previous.Scope == scope && previous.Session == session &&
            Volatile.Read(ref _disposed) == 0 && previous.Query.CanCheckout())
            return previous.Query;
        await previous.Query.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    public async ValueTask StoreAsync(Ticket ticket, string scope, string session, ClaudeLiveQuery query)
    {
        Lease? added = null, previous = null, evicted = null;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) == 0 && ticket.Owner is { } owner &&
                _slots.TryGetValue(owner, out var slot) && slot.Generation == ticket.Generation && slot.ActiveSession == session && query.CanCheckout())
            {
                previous = slot.Parked;
                slot.Parked = added = new(++_order, scope, session, query);
                var parked = _slots.Where(pair => pair.Value.Parked is not null).ToArray();
                if (parked.Length > MaximumParked)
                {
                    var oldest = parked.MinBy(pair => pair.Value.Parked!.Order);
                    evicted = oldest.Value.Parked;
                    oldest.Value.Parked = null;
                    RemoveUnused(oldest.Key, oldest.Value);
                }
            }
        }
        if (added is null)
            await query.DisposeAsync().ConfigureAwait(false);
        else
            _ = ExpireAsync(ticket.Owner!, added);
        if (previous is not null) await previous.Query.DisposeAsync().ConfigureAwait(false);
        if (evicted is not null) await evicted.Query.DisposeAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        ClaudeLiveQuery[] parked;
        lock (_gate)
        {
            parked = _slots.Values.Select(slot => slot.Parked?.Query).OfType<ClaudeLiveQuery>().ToArray();
            _slots.Clear();
        }
        foreach (var query in _owned.Keys) query.Stop();
        foreach (var query in parked) query.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private void RemoveUnused(string owner, Slot slot)
    {
        if (slot.Active == 0 && slot.Parked is null)
            _slots.Remove(owner);
    }

    private async Task ExpireAsync(string owner, Lease lease)
    {
        await Task.Delay(timeout).ConfigureAwait(false);
        lock (_gate)
        {
            if (!_slots.TryGetValue(owner, out var slot) || !ReferenceEquals(slot.Parked, lease)) return;
            slot.Parked = null;
            RemoveUnused(owner, slot);
        }
        await lease.Query.DisposeAsync().ConfigureAwait(false);
    }
}
