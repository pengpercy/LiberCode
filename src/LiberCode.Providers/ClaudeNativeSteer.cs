using System.Text.Json;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

/// <summary>Claude delivers priority:next in the existing query; the SDK may cross a native result boundary.</summary>
internal sealed class ClaudeNativeSteer
{
    private readonly Lock _gate = new();
    private readonly Queue<(string Line, bool HeldOriginal, string? MeasuredSegment)> _filtered = new();
    private readonly Queue<string> _accepted = new();
    private readonly HashSet<string> _approvalIds = new(StringComparer.Ordinal);
    private Pending? _pending;
    private ModelSetting? _modelSetting;
    private bool _mutableSettingsTouched;
    private string? _session;
    private bool _proven;
    private bool _terminal;
    private string? _foregroundBashTool;
    private string? _foregroundBashTask;
    private bool _stopEvidenceTaken;
    private bool _crossed;
    private bool _shownSpanNotice;
    private long? _holdUntil;
    public string PromptUuid { get; } = Guid.NewGuid().ToString("D");

    public string? ProvenSession { get { lock (_gate) return !_terminal && _proven ? _session : null; } }
    public bool MutableSettingsTouched { get { lock (_gate) return _mutableSettingsTouched; } }

    public bool Observe(string line, JsonElement frame, bool child, string? session)
    {
        if (child) return false;
        var type = frame.Text("type");
        lock (_gate)
        {
            if (_terminal) return false;
            if (type == "control_request" && frame.Field("request").Text("subtype") == "can_use_tool" &&
                frame.Text("request_id") is { } id)
                _approvalIds.Add(id);
            if (type == "control_cancel_request" && frame.Text("request_id") is { } cancelled)
                _approvalIds.Remove(cancelled);

            var frameSession = frame.Text("session_id");
            var frameOwner = frame.Field("session_id");
            if (type == "control_response" && _modelSetting is { Dispatched: true } setting &&
                _proven && _session == setting.Session && session == setting.Session &&
                (frameOwner.ValueKind == JsonValueKind.Undefined ||
                 frameOwner.ValueKind == JsonValueKind.String && frameSession == setting.Session))
            {
                var response = frame.Field("response");
                if (response.Text("request_id") == setting.Id && response.Text("subtype") is "success" or "error")
                    setting.Receipt.TrySetResult(response.Text("subtype") == "success");
            }

            if (session is not null && ProviderOrchestrationEvents.IsSessionId(frameSession) && frameSession == session)
            {
                _session = session;
                var lifecycle = type == "command_lifecycle";
                var state = lifecycle ? frame.Text("state") : null;
                if ((state == "started" && frame.Text("command_uuid") == PromptUuid) ||
                    ((type is "assistant" or "stream_event") && Echoes(frame, PromptUuid)))
                    _proven = true;

                ObserveForegroundTask(frame, type);
                if (_pending is { } offered)
                {
                    if (lifecycle && state == "queued" && frame.Text("command_uuid") == offered.Uuid)
                        offered.Queued = true;
                    if ((type is ("assistant" or "stream_event") && Echoes(frame, offered.Uuid)) ||
                        (lifecycle && state == "started" && frame.Text("command_uuid") == offered.Uuid))
                        offered.RootRead = true;
                }

                // A positively different root result can be a background query
                // on the same session. It cannot satisfy or terminate our steer.
                if (_proven && type == "result" && HasEcho(frame) && !Echoes(frame, PromptUuid) &&
                    (_pending is not { } active || !Echoes(frame, active.Uuid) && !Echoes(frame, active.PreviousUuid)))
                {
                    _filtered.Enqueue((line, false, null));
                    return true;
                }

                if (_pending is { } pending)
                {
                    var commandMatch = lifecycle && frame.Text("command_uuid") == pending.Uuid;
                    var echoed = (type is "assistant" or "stream_event" or "user" or "result") && Echoes(frame, pending.Uuid);
                    if (commandMatch && state is ("discarded" or "cancelled" or "refused"))
                    {
                        pending.Receipt.TrySetResult(new(null, Rejected: true));
                        _pending = null;
                        if (_holdUntil.HasValue) _holdUntil = Environment.TickCount64;
                    }
                    else if (commandMatch && state == "started" || echoed)
                    {
                        if (!pending.Accepted) _accepted.Enqueue(line);
                        pending.Accepted = true;
                        if (_crossed) _holdUntil = null;
                        pending.Receipt.TrySetResult(new(null, AcceptedSessionId: session));
                    }
                    if (type == "result" && pending.Dispatched && !echoed &&
                        (!pending.Accepted || Echoes(frame, pending.PreviousUuid) ||
                         frame.Text("terminal_reason") is "aborted_streaming" or "aborted_tools") &&
                        !_crossed)
                    {
                        _crossed = true;
                        _holdUntil = Environment.TickCount64 + 15_000;
                        _filtered.Enqueue((line, true,
                            HasExactEcho(frame, pending.PreviousUuid) ? pending.PreviousUuid : null));
                        return true;
                    }
                }
            }
            if (type == "result")
            {
                _terminal = true;
                _modelSetting?.Receipt.TrySetResult(null);
                _pending?.Receipt.TrySetResult(new(null));
            }
            return false;
        }
    }

    private void ObserveForegroundTask(JsonElement frame, string? type)
    {
        if (type == "assistant" && HasExactEcho(frame, PromptUuid) &&
            frame.Field("message").Field("content") is { ValueKind: JsonValueKind.Array } content)
        {
            foreach (var part in content.EnumerateArray())
                if (part.Text("type") == "tool_use" && part.Text("name") == "Bash" &&
                    part.Text("id") is { Length: > 0 and <= 512 } tool)
                {
                    if (_foregroundBashTool != tool) _foregroundBashTask = null;
                    _foregroundBashTool = tool;
                }
        }
        if (type == "system" && frame.Text("subtype") == "task_started" &&
            frame.Text("task_type") == "local_bash" &&
            frame.Field("is_backgrounded").ValueKind == JsonValueKind.False &&
            _foregroundBashTool is { } foreground && frame.Text("tool_use_id") == foreground &&
            frame.Text("task_id") is { Length: > 0 and <= 512 } task)
            _foregroundBashTask = task;
        if (_foregroundBashTask is { } running &&
            ((type == "system" && frame.Text("subtype") == "task_notification" && frame.Text("task_id") == running) ||
             (type == "user" && frame.Field("message").Field("content") is { ValueKind: JsonValueKind.Array } parts &&
              parts.EnumerateArray().Any(part => part.Text("type") == "tool_result" &&
                                                part.Text("tool_use_id") == _foregroundBashTool))))
            _foregroundBashTask = null;
    }

    public string? TakeUnreadGuideOnExplicitStop()
    {
        lock (_gate)
        {
            if (_stopEvidenceTaken || _terminal || !_proven ||
                _pending is not { RootRead: false, ForegroundTask: { } task, AuthoredText: { } text } pending ||
                (!pending.Written && !pending.Queued) || _foregroundBashTask != task)
                return null;
            _stopEvidenceTaken = true;
            return text;
        }
    }

    public bool TakeFilteredResult(string line, out bool heldOriginal, out string? measuredSegment)
    {
        lock (_gate)
        {
            heldOriginal = false;
            measuredSegment = null;
            if (!_filtered.TryPeek(out var item) || item.Line != line) return false;
            _filtered.Dequeue();
            heldOriginal = item.HeldOriginal;
            measuredSegment = item.MeasuredSegment;
            return true;
        }
    }

    public bool TakeAcceptance(string line)
    {
        lock (_gate) return _accepted.TryPeek(out var first) && first == line && _accepted.TryDequeue(out _);
    }

    public bool IsExactAcceptedUsageResult(JsonElement frame)
    {
        lock (_gate)
            return _pending is { Accepted: true } pending && frame.Text("session_id") == _session &&
                HasExactEcho(frame, pending.Uuid);
    }

    public bool HasAcceptedContinuation { get { lock (_gate) return _crossed && _pending?.Accepted == true; } }

    public bool TakeCrossedNotice()
    {
        lock (_gate)
        {
            if (!_crossed || _shownSpanNotice || _pending?.Accepted != true) return false;
            _shownSpanNotice = true;
            return true;
        }
    }

    public bool WaitingForContinuation { get { lock (_gate) return _holdUntil.HasValue && _pending?.Accepted != true; } }

    public TimeSpan? HoldRemaining()
    {
        lock (_gate)
            return _holdUntil is { } deadline ? TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64)) : null;
    }

    public void ApprovalResolved(string id)
    {
        lock (_gate) _approvalIds.Remove(id);
    }

    private async Task<bool?> ApplySettingAsync(NativeSteerRequest request, ClaudeTurnInput input,
        string payload, Func<bool> providerStillOwnsTurn, CancellationToken token)
    {
        var setting = new ModelSetting(Guid.NewGuid().ToString("D"), request.ThreadId);
        lock (_gate)
        {
            if (!CanChangeSettings(request, setting.Session) || _modelSetting is not null) return null;
            _modelSetting = setting;
        }
        try
        {
            await input.SendAsync("{\"type\":\"control_request\",\"request_id\":" + Quote(setting.Id) +
                ",\"request\":" + payload + "}", token, mayWrite: () =>
            {
                // The read pump takes its owner lock first. Keep that order and
                // check again under the same write semaphore as the control frame.
                if (!providerStillOwnsTurn() || request.HasLiveLease?.Invoke() != true) return false;
                lock (_gate)
                {
                    if (!CanChangeSettings(request, setting.Session) || !ReferenceEquals(_modelSetting, setting)) return false;
                    setting.Dispatched = true;
                    _mutableSettingsTouched = true;
                    return true;
                }
            });
            return setting.Dispatched ? await setting.Receipt.Task.WaitAsync(token) : null;
        }
        finally
        {
            lock (_gate)
                if (ReferenceEquals(_modelSetting, setting)) _modelSetting = null;
        }
    }

    private bool CanChangeSettings(NativeSteerRequest request, string session) =>
        !_terminal && _proven && _session == session && request.ExpectedTurnId == PromptUuid &&
        _pending is not { Accepted: false } && !_holdUntil.HasValue && _approvalIds.Count == 0;

    public async ValueTask<NativeSteerReceipt> SendAsync(NativeSteerRequest request, ClaudeTurnInput input,
        CancellationToken wireLifetime, CancellationToken caller, Func<bool> providerStillOwnsTurn)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(wireLifetime, caller);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        Pending? offered = null;
        Pending? previous = null;
        var previousCrossed = false;
        var previousNotice = false;
        var attempted = false;
        var switchesModel = request.RequestedClaudeSelection is not null;
        NativeSteerReceipt NotDelivered() => new(null, Rejected: !switchesModel || !MutableSettingsTouched);
        try
        {
            if (request.RequestedClaudeSelection is { } selection)
            {
                var model = ProviderSetup.ClaudeWireModel(selection);
                var effort = ProviderSetup.ClaudeWireEffort(selection.Effort, selection.ModelId);
                if (string.IsNullOrWhiteSpace(model) || model.Length > 160 || model.Any(char.IsControl) ||
                    effort is not ("" or "low" or "medium" or "high" or "xhigh" or "max") ||
                    selection.ServiceTier is not (null or "fast" or "standard"))
                    return new(null, Rejected: true);
                // Keep the fixed wire shape usable with reflection-free Native AOT.
                var flags = "{\"effortLevel\":" + (effort.Length == 0 ? "null" : Quote(effort)) +
                    ",\"fastMode\":" + (selection.ServiceTier is null ? "null" : selection.ServiceTier == "fast" ? "true" : "false") +
                    ",\"ultracode\":" + (selection.Ultracode is { } enabled ? enabled ? "true" : "false" : "null") + "}";
                if (await ApplySettingAsync(request, input, "{\"subtype\":\"set_model\",\"model\":" + Quote(model) + "}",
                    providerStillOwnsTurn, timeout.Token) != true ||
                    await ApplySettingAsync(request, input, "{\"subtype\":\"apply_flag_settings\",\"settings\":" + flags + "}",
                        providerStillOwnsTurn, timeout.Token) != true)
                    return NotDelivered();
            }

            string? session;
            lock (_gate)
            {
                if (_terminal || !_proven || _session != request.ThreadId || request.ExpectedTurnId != PromptUuid ||
                    _pending is { Accepted: false } || _holdUntil.HasValue || _approvalIds.Count != 0)
                    return new(null, Rejected: !switchesModel || !_mutableSettingsTouched);
                previous = _pending;
                previousCrossed = _crossed;
                previousNotice = _shownSpanNotice;
                offered = new(Guid.NewGuid().ToString("D"), previous?.Uuid ?? PromptUuid)
                {
                    ForegroundTask = _foregroundBashTask,
                    AuthoredText = _foregroundBashTask is null ? null : request.Text
                };
                _pending = offered;
                _crossed = _shownSpanNotice = false;
                session = _session;
            }
            var frame = "{\"type\":\"user\",\"uuid\":" + Quote(offered.Uuid) +
                ",\"session_id\":" + Quote(session!) + ",\"parent_tool_use_id\":null,\"priority\":\"next\",\"message\":{\"role\":\"user\",\"content\":" +
                Quote(request.Text) + "}}";
            await input.SendAsync(frame, timeout.Token, mayWrite: () =>
            {
                if (switchesModel && (!providerStillOwnsTurn() || request.HasLiveLease?.Invoke() != true)) return false;
                lock (_gate)
                {
                    if (_terminal || _approvalIds.Count != 0 || !ReferenceEquals(_pending, offered)) return false;
                    attempted = true;
                    offered.Dispatched = true;
                    return true;
                }
            });
            if (!attempted)
            {
                RestorePrevious();
                return NotDelivered();
            }
            lock (_gate) offered.Written = true;
            var receipt = await offered.Receipt.Task.WaitAsync(timeout.Token);
            return switchesModel && receipt.Rejected ? new(null) : receipt;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException)
        {
            if (offered?.Receipt.Task.IsCompletedSuccessfully == true)
            {
                var receipt = await offered.Receipt.Task;
                return switchesModel && receipt.Rejected ? new(null) : receipt;
            }
            if (!attempted) RestorePrevious();
            return attempted ? new(null) : NotDelivered();
        }

        void RestorePrevious()
        {
            lock (_gate)
            {
                if (offered is null || !ReferenceEquals(_pending, offered)) return;
                _pending = previous;
                _crossed = previousCrossed;
                _shownSpanNotice = previousNotice;
            }
        }
    }

    public void Retire()
    {
        lock (_gate)
        {
            _terminal = true;
            _modelSetting?.Receipt.TrySetResult(null);
            _pending?.Receipt.TrySetResult(new(null));
        }
    }

    private static bool HasExactEcho(JsonElement frame, string id)
    {
        var scalar = frame.Field("user_message_uuid");
        var list = frame.Field("user_message_uuids");
        var scalarPresent = scalar.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
        if (scalarPresent && (scalar.ValueKind != JsonValueKind.String || scalar.GetString() != id))
            return false;
        if (list.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return scalarPresent;
        return list.ValueKind == JsonValueKind.Array && list.GetArrayLength() == 1 &&
            list[0].ValueKind == JsonValueKind.String && list[0].GetString() == id;
    }

    private static bool HasEcho(JsonElement frame) => frame.Text("user_message_uuid") is { Length: > 0 } ||
        frame.Field("user_message_uuids") is { ValueKind: JsonValueKind.Array } ids &&
        ids.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 });

    private static bool Echoes(JsonElement frame, string id) =>
        frame.Text("user_message_uuid") == id ||
        frame.Field("user_message_uuids") is { ValueKind: JsonValueKind.Array } ids &&
        ids.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == id);

    private sealed class ModelSetting(string id, string session)
    {
        public string Id { get; } = id;
        public string Session { get; } = session;
        public bool Dispatched { get; set; }
        public TaskCompletionSource<bool?> Receipt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Pending(string uuid, string previousUuid)
    {
        public string Uuid { get; } = uuid;
        public string PreviousUuid { get; } = previousUuid;
        public string? ForegroundTask { get; init; }
        public string? AuthoredText { get; init; }
        public bool Written { get; set; }
        public bool Queued { get; set; }
        public bool RootRead { get; set; }
        public bool Accepted { get; set; }
        public bool Dispatched { get; set; }
        public TaskCompletionSource<NativeSteerReceipt> Receipt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
