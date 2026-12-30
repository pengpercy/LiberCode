using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Mcp;
using static LiberCode.Providers.ProviderWire;
using ActivityKind = LiberCode.Contracts.ActivityKind;

namespace LiberCode.Providers;

public sealed partial class CodexCliDriver
{
    private const int MaximumInlineImageBase64 = (SentAttachmentPresentation.MaximumPreviewBytes + 2) / 3 * 4;
    private static readonly TimeSpan InitializeLimit = TimeSpan.FromSeconds(30);
    private readonly TimeSpan _startupDeadline;
    private readonly Func<OrchestratorMcpServer, RetainedOrchestratorPipe> _createRetainedBridge;
    private readonly Func<CancellationToken, ValueTask>? _afterParkedDisposal;

    public CodexCliDriver() : this(TimeSpan.FromSeconds(60)) { }

    internal CodexCliDriver(TimeSpan startupDeadline, TimeSpan? liveIdleLimit = null,
        Func<OrchestratorMcpServer, RetainedOrchestratorPipe>? createRetainedBridge = null,
        Func<CancellationToken, ValueTask>? afterParkedDisposal = null)
    {
        _startupDeadline = startupDeadline;
        _createRetainedBridge = createRetainedBridge ?? (server => new RetainedOrchestratorPipe(server));
        _liveIdleLimit = liveIdleLimit ?? TimeSpan.FromMinutes(2);
        _afterParkedDisposal = afterParkedDisposal;
    }

    internal static bool IsSupportedServiceTier(string? tier) => tier is "fast" or "priority" or "ultrafast" or "flex";

    internal static string ServiceTierField(string? tier) =>
        IsSupportedServiceTier(tier) ? ",\"serviceTier\":" + Quote(tier!) : "";

    public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (request.ManualCodexResume is { } manual &&
            (!manual.Matches(request) || request.ConfirmManualCodexResume is null))
        {
            yield return new(ProviderStreamEventKind.Error, "无法确认原 Codex 会话可续接，未发送消息。");
            yield break;
        }
        if (request.ManualCodexResume is null && string.IsNullOrWhiteSpace(request.Prompt) &&
            request.Attachments is not { Count: > 0 })
        {
            yield return new(ProviderStreamEventKind.Error, "没有要发送的 Codex 消息。");
            yield break;
        }
        if (request.RequireExactResume && !ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId))
        {
            yield return new(ProviderStreamEventKind.Error, "Codex 原生会话不可用，未发送消息。");
            yield break;
        }
        if (request.Launch?.Arguments.Any(ConflictsWithAppServer) == true)
        {
            yield return new(ProviderStreamEventKind.Error, "Codex 自定义参数与会话权限或 App Server 通道冲突。");
            yield break;
        }
        ct.ThrowIfCancellationRequested();
        var owner = request.ConversationOwnerId;
        if (!EnterLiveOwner(request.Selection.InstanceId, owner, out var instanceGeneration))
        {
            yield return new(ProviderStreamEventKind.Error, "此 Codex 会话已有正在运行的请求。");
            yield break;
        }
        try
        {
            if (ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId) &&
                !ClaimNativeOwner(request, request.ResumeSessionId!, instanceGeneration))
            {
                yield return new(ProviderStreamEventKind.Error, "Codex 原生会话不属于当前 LiberCode 会话或账号，未发送消息。");
                yield break;
            }

            if (TryPrepareScopedTurn(request) is { } prepared)
            {
                var unsupported = false;
                await using (var scoped = ExecuteTurnCoreAsync(request, prepared.Start, prepared.Scope, prepared.ManagedHome, prepared.Epoch, instanceGeneration, ct).GetAsyncEnumerator(ct))
                {
                    // Observed startup phases can precede the first initialize response.
                    // The compatibility exception is only thrown before any thread or prompt.
                    var onlyStartupStatus = true;
                    while (true)
                    {
                        bool next;
                        try { next = await scoped.MoveNextAsync(); }
                        catch (CodexScopedAppServerUnavailableException) when (onlyStartupStatus)
                        {
                            unsupported = true;
                            break;
                        }
                        if (!next) break;
                        onlyStartupStatus &= scoped.Current.Kind == ProviderStreamEventKind.StartupPhase;
                        yield return scoped.Current;
                    }
                    if (!unsupported) yield break;
                }
                if (request.StartupBoundary is { } startup && !await startup.BeforeCompatibilityFallback(ct))
                {
                    yield return new(ProviderStreamEventKind.Error, "启动归属已变更，未开始 Codex 兼容重试。");
                    yield break;
                }
            }
            await foreach (var item in ExecuteTurnCoreAsync(request, CreateCodexTurnStartInfo(request, scoped: false), null, null, 0, instanceGeneration, ct))
                yield return item;
        }
        finally { LeaveLiveOwner(owner); }
    }

    private static (ProcessStartInfo Start, string Scope, string? ManagedHome, long Epoch)? TryPrepareScopedTurn(ProviderTurnRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ConversationOwnerId) ||
            string.IsNullOrWhiteSpace(request.CodexThreadReuseScope) ||
            request.Launch is not { Remote: null, Arguments.Count: 0 } || request.Orchestrator is null)
            return null;

        var start = CreateCodexTurnStartInfo(request, scoped: true);
        CodexProcessSession.ApplyLocalEnvironment(start);
        var launchScope = ProviderSetup.TryCodexAppServerScope(request.Selection.InstanceId, request.Configuration, start);
        if (launchScope is null) return null;
        string? managedHome = null;
        if (request.Configuration?.LoginMethod == "managed" &&
            (!start.Environment.TryGetValue("CODEX_HOME", out managedHome) || string.IsNullOrWhiteSpace(managedHome)))
            return null;
        if (ProviderSetup.CodexManagedAuthEpoch(managedHome) is not { } epoch) return null;
        var scope = string.Join('\0', new[]
        {
            request.CodexThreadReuseScope, launchScope, request.RuntimeMode.ToString(),
            request.InteractionMode.ToString(), request.IsDelegated.ToString(), epoch.ToString(CultureInfo.InvariantCulture),
            CanRetainOrchestrator(request) ? "retained-mcp:" + request.Selection.ModelId : "one-turn-mcp",
            CanRetainOrchestrator(request) ? request.Selection.ServiceTier ?? "" : ""
        }.Concat(request.AdditionalWorkingDirectories ?? []));
        return (start, scope, managedHome, epoch);
    }

    private static bool CanRetainOrchestrator(ProviderTurnRequest request) =>
        request.CodexOrchestrator is not null && !request.IsDelegated &&
        request.Orchestrator is { Arguments: [.., "--mcp-bridge", _] };

    private static ProcessStartInfo CreateCodexTurnStartInfo(ProviderTurnRequest request, bool scoped)
    {
        var start = new ProcessStartInfo(request.Launch?.Executable ?? "codex")
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        request.Launch?.Apply(start);
        if (!scoped && request.Orchestrator is { } orchestrator)
        {
            AddConfig("mcp_servers.libercode.command=" + ProviderOrchestrator.Encode(orchestrator.Command));
            AddConfig("mcp_servers.libercode.args=[" + string.Join(',', orchestrator.Arguments.Select(ProviderOrchestrator.Encode)) + "]");
        }
        void AddConfig(string value)
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(value);
        }
        start.ArgumentList.Add("app-server");
        return ProviderSetup.WrapRemote(start, request.Launch);
    }

    private async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnCoreAsync(ProviderTurnRequest request, ProcessStartInfo start,
        string? scope, string? managedHome, long authEpoch, long instanceGeneration, [EnumeratorCancellation] CancellationToken ct)
    {
        var reuseCandidate = scope is not null;
        var goal = request.CodexGoal;
        if (goal is not null && (!reuseCandidate || request.IsDelegated || request.ImportedNativeSession ||
            request.ManualCodexResume is not null || request.Command is not null || request.InteractionMode == InteractionMode.Plan ||
            request.Attachments is { Count: > 0 } || CodexGoalCommand.Parse(request.Prompt) != goal))
        {
            yield return new(ProviderStreamEventKind.Error, "此 Codex 会话不支持原生目标，未发送消息。");
            yield break;
        }
        string? goalReply = null;
        var goalActive = false;
        var nativeCompact = reuseCandidate && request.Launch?.Remote is null &&
            !request.IsDelegated && request.Command is null && request.InteractionMode != InteractionMode.Plan &&
            request.Attachments is not { Count: > 0 } &&
            ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId) &&
            request.Prompt.AsSpan().Trim().SequenceEqual("/compact".AsSpan());
        var useRetainedBridge = reuseCandidate && CanRetainOrchestrator(request);
        // Compact's reply does not carry a turn ID. A clean process ensures
        // an older same-thread turn cannot be mistaken for this admission.
        var connection = await RentLiveAsync(start, scope, request.Selection.InstanceId, instanceGeneration,
            request.ConversationOwnerId, request.ResumeSessionId, request.Launch?.Remote is null, ct, requireFresh: nativeCompact || goal is not null);
        var process = connection.Process;
        var output = connection.Output;
        var writer = process.StandardInput;
        var stop = ct.Register(connection.Stop);
        using var approvalsLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, output.Disconnected);
        var approvals = new ProviderApprovals(approvalsLifetime.Token);
        string? activeThreadId = null, activeTurnId = null, settledNativeId = null;
        var loadSettlement = NativeLoadSettlement.None;
        var pendingTurnRequest = 0;
        var bridgeAdmitted = 0;
        // Process pooling is not a prerequisite for native steering. A modern
        // standalone local worker still owns one exact thread and turn.
        var hasLocalAuthority = request.Launch?.Remote is null &&
            request.ConversationOwnerId is { Length: > 0 } && request.CodexThreadReuseScope is { Length: > 0 };
        var steering = hasLocalAuthority && !request.IsDelegated && request.InteractionMode != InteractionMode.Plan &&
            request.Command is null && !request.Prompt.AsSpan().TrimStart().StartsWith("/", StringComparison.Ordinal) &&
            request.NativeSteerRunId is { } runId && runId != Guid.Empty && request.RegisterNativeSteer is not null
            ? new CodexTurnSteerTransport(connection, () => Volatile.Read(ref activeThreadId),
                () => Volatile.Read(ref activeTurnId), HasCurrentAuth, ct)
            : null;
        var steerRegistered = false;
        var nativeStartPending = false;
        var queuedStopOffered = false;
        var transportTerminal = 0;
        CancellationToken explicitStop = hasLocalAuthority && !request.IsDelegated && request.Command is null &&
            request.ManualCodexResume is null ? request.ExplicitCodexStop : default;
        void RetireQueuedStopOffer()
        {
            if (!queuedStopOffered) return;
            queuedStopOffered = false;
            request.SetCodexQueuedStopAvailable?.Invoke(false);
        }
        ProviderResumeRefusal? startupRefusal = null;
        var supportsPlanMode = reuseCandidate;
        var questionState = new CodexQuestionState();
        connection.Observe(line =>
        {
            steering?.Observe(line);
            var pending = Volatile.Read(ref pendingTurnRequest);
            if (pending != 0 || line.Contains("serverRequest/resolved", StringComparison.Ordinal) ||
                line.Contains("turn/completed", StringComparison.Ordinal) ||
                useRetainedBridge && line.Contains("mcpToolCall", StringComparison.Ordinal))
            {
                var frame = Parse(line);
                var body = frame.Field("params");
                var method = frame.Text("method");
                if (explicitStop.CanBeCanceled && method == "turn/completed" && frame.RpcId() is null &&
                    Volatile.Read(ref activeThreadId) is { } terminalThread && body.Text("threadId") == terminalThread &&
                    Volatile.Read(ref activeTurnId) is { } terminalTurn && body.Field("turn").Text("id") == terminalTurn)
                    Volatile.Write(ref transportTerminal, 1);
                if (useRetainedBridge && connection.Bridge is { } bridge)
                {
                    if (pending != 0 && frame.IsResponse(pending) &&
                        frame.Field("result").Field("turn").Text("id") is { } admitted &&
                        ProviderOrchestrationEvents.IsSessionId(admitted) && HasCurrentAuth())
                    {
                        Volatile.Write(ref activeTurnId, admitted);
                        Interlocked.CompareExchange(ref pendingTurnRequest, 0, pending);
                        if (bridge.Begin(request.CodexOrchestrator!, approvalsLifetime.Token))
                            Volatile.Write(ref bridgeAdmitted, 1);
                    }
                    if (Volatile.Read(ref activeThreadId) is { } nativeThread && body.Text("threadId") == nativeThread)
                    {
                        var activeTurn = Volatile.Read(ref activeTurnId);
                        if (method == "turn/completed" && activeTurn is not null && body.Field("turn").Text("id") == activeTurn)
                            bridge.End();
                        var item = body.Field("item");
                        if (activeTurn is not null && body.Text("turnId") == activeTurn &&
                            item.Text("type") == "mcpToolCall" && item.Text("server") == "libercode" &&
                            item.Text("id") is { Length: > 0 and <= 256 } itemId)
                        {
                            if (method == "item/completed") bridge.Complete(itemId);
                            else if (method == "item/started" && item.Text("tool") is { Length: > 0 and <= 128 } tool &&
                                HasCurrentAuth())
                                bridge.Announce(itemId, tool, item.Field("arguments"));
                        }
                    }
                }
                if (Volatile.Read(ref activeThreadId) is { } thread && body.Text("threadId") == thread)
                {
                    if (frame.Text("method") == "serverRequest/resolved" &&
                        (body.Text("turnId") is not { } scoped || scoped == Volatile.Read(ref activeTurnId)) &&
                        FormatRpcId(body.Field("requestId")) is { } resolved)
                        questionState.ObserveResolved(resolved);
                    if (frame.Text("method") == "turn/completed" && body.Field("turn").Text("id") is { } terminal)
                        questionState.ObserveTerminal(terminal);
                }
            }
            ObserveResolved(line, approvals, Volatile.Read(ref activeThreadId), Volatile.Read(ref activeTurnId));
        });
        try
        {
            var policy = ResolvePolicy(request);
            ct.ThrowIfCancellationRequested();
            var startupPhase = request.Launch?.Remote is not null ? "connecting" :
                useRetainedBridge && connection.IsThreadLoaded(request.ResumeSessionId) ? "ready" :
                ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId) ? "resume" :
                connection.Initialized ? "ready" : "starting";
            yield return new(ProviderStreamEventKind.StartupPhase, startupPhase);
            var earlyFrames = new Queue<string>();
            var earlyMcpStartup = new Queue<string>();
            var startup = await StartTurnAsync(policy, earlyFrames, earlyMcpStartup);
            ct.ThrowIfCancellationRequested();
            if (startup.Failure is { } failure)
            {
                yield return new(ProviderStreamEventKind.Error, failure) { ResumeRefusal = startupRefusal };
                yield break;
            }
            var threadId = startup.ThreadId!;
            if (goalReply is not null)
            {
                yield return new(ProviderStreamEventKind.SessionIdentity, threadId);
                yield return new(ProviderStreamEventKind.TextDelta, goalReply, StartsMessage: true);
                yield return new(ProviderStreamEventKind.Completed, "");
                yield break;
            }
            var turnId = startup.TurnId!;
            if (steering is not null && supportsPlanMode && HasCurrentAuth() && !output.Disconnected.IsCancellationRequested &&
                ProviderOrchestrationEvents.IsSessionId(turnId) && steering.CanRegister(turnId))
            {
                var identity = new NativeSteerTurnIdentity(request.NativeSteerRunId!.Value, threadId, turnId);
                var running = new ComposerRunningTurn(request.Selection, request.RuntimeMode, request.InteractionMode);
                steerRegistered = true;
                request.RegisterNativeSteer!(new(identity, new NativeSteerLease(identity, running, true, steering.SendAsync,
                    retainCorrelatedReceiptOnTerminal: true, allowsCodexFastSteer: true)));
            }
            if (explicitStop.CanBeCanceled && nativeStartPending && HasCurrentAuth() &&
                !output.Disconnected.IsCancellationRequested && Volatile.Read(ref transportTerminal) == 0)
            {
                queuedStopOffered = true;
                request.SetCodexQueuedStopAvailable?.Invoke(true);
            }
            yield return new(ProviderStreamEventKind.SessionIdentity, threadId, NativeTurnId: turnId);
            if (request.InteractionMode != InteractionMode.Plan && request.RuntimeMode == RuntimeMode.Auto)
                yield return new(ProviderStreamEventKind.PermissionNotice, "Codex 自动运行工作区内的操作，提供方要求的审批由你确认。");
            var mcpFailures = new HashSet<string>(StringComparer.Ordinal);
            var streamedItems = new HashSet<string>(StringComparer.Ordinal);
            var watchReplies = hasLocalAuthority && !request.IsDelegated ? new CodexWatchReplyTracker() : null;
            var asyncQuestionItems = new HashSet<string>(StringComparer.Ordinal);
            var activeCommandReviews = new Dictionary<string, string?>(StringComparer.Ordinal);
            var runningImages = new HashSet<string>(StringComparer.Ordinal);
            var emittedImages = new HashSet<string>(StringComparer.Ordinal);
            var viewedImages = hasLocalAuthority && !request.IsDelegated && request.Attachments is { Count: > 0 }
                ? new CodexViewedImages() : null;
            var codexHome = request.Launch?.Remote is null
                ? (start.Environment.TryGetValue("CODEX_HOME", out var configuredHome) && !string.IsNullOrWhiteSpace(configuredHome)
                    ? configuredHome : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"))
                : null;

            ProviderStreamEvent? ObserveImage(string? imageMethod, JsonElement imageBody)
            {
                if (codexHome is null || imageMethod is not ("item/started" or "item/completed") ||
                    imageBody.Text("threadId") != threadId || imageBody.Text("turnId") != turnId) return null;
                var image = imageBody.Field("item");
                if (image.Text("type") != "imageGeneration" || image.Text("id") is not { Length: > 0 and <= 200 } imageId)
                    return null;
                if (imageMethod == "item/started")
                {
                    if (runningImages.Count < 32 && !emittedImages.Contains(imageId)) runningImages.Add(imageId);
                    return null;
                }
                runningImages.Remove(imageId);
                if (image.Text("status") != "completed" ||
                    image.Field("failure").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ||
                    emittedImages.Count >= 8 || emittedImages.Contains(imageId)) return null;
                var path = image.Text("savedPath") is { Length: > 0 and <= 4096 } saved ? saved : null;
                var inline = path is null && image.Text("result") is { Length: > 0 and <= MaximumInlineImageBase64 } result ? result : null;
                if (path is null && inline is null) return null;
                emittedImages.Add(imageId);
                return new(ProviderStreamEventKind.GeneratedImage, "", ActivityId: imageId,
                    Image: new(codexHome, threadId, path, inline));
            }

            async Task<string?> ReadLateImageFrameAsync(CancellationToken token)
            {
                try { return earlyFrames.TryDequeue(out var queued) ? queued : await output.ReadAsync(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested && !ct.IsCancellationRequested)
                { return null; }
            }
            var tokens = new CodexTokenAccounting(threadId, turnId);
            var limitEvidence = new CodexUsageLimit(CodexUsageLimit.ProcessZone(start, request.Launch?.Remote is not null));
            async Task ReadUsageLimitResetAsync()
            {
                // Read on the same account and receiver after the matching turn has settled.
                // A pushed snapshot received during the request is newer than its response.
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                var previous = limitEvidence.SnapshotVersion;
                var id = connection.RequestId();
                try
                {
                    await connection.SendSerializedAsync(Request(id, "account/rateLimits/read", "null"), deadline.Token);
                    while ((earlyFrames.TryDequeue(out var queued) ? queued : await output.ReadAsync(deadline.Token)) is { } pending)
                    {
                        var received = Parse(pending);
                        if (received.IsResponse(id))
                        {
                            if (limitEvidence.SnapshotVersion == previous)
                                limitEvidence.ObserveSnapshot(CodexUsageLimit.ReadSnapshot(received.Field("result")));
                            break;
                        }
                        if (HasCurrentAuth()) tokens.Observe(received);
                        if (received.Text("method") == "account/rateLimits/updated" && received.RpcId() is null)
                            limitEvidence.ObserveSnapshot(received.Field("params").Field("rateLimits"));
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (IOException) when (!ct.IsCancellationRequested) { }
                catch (InvalidOperationException) when (!ct.IsCancellationRequested) { }
            }
            var retry = new CodexProviderRetry();
            var fileChanges = new Dictionary<string, string>(StringComparer.Ordinal);
            string? stoppedHookReason = null;
            var stopRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stopRegistration = explicitStop.Register(() => stopRequested.TrySetResult());
            using var stopGrace = explicitStop.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
            var stopping = false;
            var interruptClaimed = false;
            var interruptWritten = false;
            var interruptRequestId = 0;
            var interruptAccepted = false;
            var stopExpired = false;
            void ArmStop()
            {
                if (stopping) return;
                stopping = true;
                stopGrace!.CancelAfter(TimeSpan.FromSeconds(4));
            }
            async Task<bool> TryInterruptAsync()
            {
                if (!stopping || nativeStartPending || interruptClaimed || !HasCurrentAuth() ||
                    output.Disconnected.IsCancellationRequested || Volatile.Read(ref transportTerminal) != 0)
                    return true;
                // Claim the one write before flushing; a failed flush is ambiguous.
                interruptClaimed = true;
                var deadline = stopGrace!.Token;
                try
                {
                    await connection.Writes.WaitAsync(deadline).ConfigureAwait(false);
                    try
                    {
                        deadline.ThrowIfCancellationRequested();
                        if (!HasCurrentAuth() || output.Disconnected.IsCancellationRequested ||
                            Volatile.Read(ref transportTerminal) != 0) return true;
                        interruptRequestId = connection.RequestId();
                        await SendAsync(writer, Request(interruptRequestId, "turn/interrupt",
                            "{\"threadId\":" + Quote(threadId) + ",\"turnId\":" + Quote(turnId) + "}"), deadline);
                        interruptWritten = true;
                        return true;
                    }
                    finally { connection.Writes.Release(); }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
                { return false; }
                catch (IOException) when (!ct.IsCancellationRequested) { return false; }
            }

            async Task<string?> ReadNextTurnFrameAsync()
            {
                if (earlyMcpStartup.TryDequeue(out var queued) || earlyFrames.TryDequeue(out queued)) return queued;
                if (stopGrace is null) return await output.ReadAsync(ct);
                // Keep the existing pending read if Stop arrives while it is waiting.
                var read = output.ReadAsync(stopGrace.Token).AsTask();
                if (!stopping && await Task.WhenAny(read, stopRequested.Task) != read)
                {
                    ArmStop();
                    if (!await TryInterruptAsync())
                    {
                        stopExpired = true;
                        stopGrace.Cancel();
                        try { await read; }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                        return null;
                    }
                }
                try { return await read; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && stopGrace.IsCancellationRequested)
                { stopExpired = true; return null; }
            }

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (explicitStop.IsCancellationRequested) ArmStop();
                if (stopping && !HasCurrentAuth()) yield break;
                if (earlyMcpStartup.Count == 0 && earlyFrames.Count == 0 && !await TryInterruptAsync())
                { stopExpired = true; break; }
                if (await ReadNextTurnFrameAsync() is not { } line) break;
                ct.ThrowIfCancellationRequested();
                if (stopping && !HasCurrentAuth()) yield break;
                var frame = Parse(line);
                var method = frame.Text("method");
                if (method is null)
                {
                    if (interruptWritten && frame.IsResponse(interruptRequestId) &&
                        frame.Field("error").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
                        frame.Field("result").ValueKind is JsonValueKind.Object or JsonValueKind.Null)
                        interruptAccepted = true;
                    continue;
                }
                var body = frame.Field("params");
                if (method == McpStartupStatus && frame.Field("id").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                {
                    var startupTurn = body.Field("turnId");
                    if (hasLocalAuthority && !request.IsDelegated && HasCurrentAuth() &&
                        body.Text("threadId") == threadId && body.Text("status") == "failed" &&
                        (startupTurn.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || body.Text("turnId") == turnId) &&
                        body.Text("name") is { Length: > 0 and <= 128 } server && server != "libercode" &&
                        char.IsAsciiLetterOrDigit(server[0]) && server.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.') &&
                        mcpFailures.Count < 32 && mcpFailures.Add(server))
                    {
                        var signIn = body.Text("failureReason") == "reauthenticationRequired" ||
                            body.Text("error") == $"The {server} MCP server is not logged in. Run `codex mcp login {server}`.";
                        // The notice carries only a scoped server name, not vendor error text or a command.
                        yield return new(ProviderStreamEventKind.PermissionNotice, $"MCP server {server} failed to start")
                        { CodexMcpStartup = new(server, signIn) };
                    }
                    continue;
                }
                if (watchReplies is not null && method.StartsWith("item/", StringComparison.Ordinal))
                {
                    if (frame.Field("id").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                        watchReplies.Observe(method, body, threadId, turnId);
                    else watchReplies = new(); // RPCs are not lifecycle notifications.
                }
                var asyncItem = body.Field("item");
                var offered = asyncItem.Field("questions");
                if (method == "item/completed" && asyncItem.Text("type") == "agentMessage" &&
                    asyncItem.Text("delivery") == "async" && offered.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
                    (offered.ValueKind != JsonValueKind.Array || offered.GetArrayLength() != 0))
                {
                    if (frame.Field("id").ValueKind == JsonValueKind.Undefined && hasLocalAuthority &&
                        !request.IsDelegated && HasCurrentAuth() && body.Text("threadId") == threadId &&
                        body.Text("turnId") == turnId && DecodeAsyncCodexQuestion(asyncItem, threadId, turnId) is { } question &&
                        asyncQuestionItems.Count < 16 && asyncQuestionItems.Add(question.NativeItemId))
                        yield return new(ProviderStreamEventKind.CodexAsyncQuestion, "") { CodexAsyncQuestion = question };
                    // This item is metadata for a later ordinary message, not a second assistant reply or an approval RPC.
                    continue;
                }
                if (frame.RpcId() is { } id)
                {
                    var matches = body.Text("threadId") == threadId && body.Text("turnId") == turnId;
                    // Once shared, a late request from a prior conversation is
                    // not ours to deny or resolve: even its wire ID may collide.
                    if (method == UserInputRequest)
                    {
                        // Never send replies for another thread or turn, even on a one-shot connection.
                        if (!matches) continue;
                        if (!questionState.TryClaim(turnId, id))
                        {
                            steering?.ApprovalHandled(turnId, id);
                            if (!questionState.IsOverflowed) continue;
                            yield return new(ProviderStreamEventKind.UserQuestionUnavailable, "invalid");
                            yield break;
                        }
                        var supported = request.Launch?.Remote is null && !request.IsDelegated &&
                            ProviderOrchestrationEvents.IsSessionId(threadId) && ProviderOrchestrationEvents.IsSessionId(turnId) &&
                            HasCurrentAuth();
                        ProviderUserQuestion? question = null;
                        var reason = "unsupported";
                        if (!supported || !ProviderUserQuestion.TryParse(id, body, out question, out reason))
                        {
                            await ReplyToQuestionAsync(turnId, id, UserInputError(id, -32602, "User input is unavailable."));
                            steering?.ApprovalHandled(turnId, id);
                            yield return new(ProviderStreamEventKind.UserQuestionUnavailable, reason);
                            continue;
                        }
                        if (!questionState.TryActivate(turnId, question!)) continue;
                        // Bind the short-lived card to this RPC, never the conversation message stream.
                        using var questionDeadline = CancellationTokenSource.CreateLinkedTokenSource(approvalsLifetime.Token);
                        questionDeadline.CancelAfter(TimeSpan.FromMinutes(5));
                        using var questionCancellation = questionDeadline.Token.Register(question!.Retire);
                        if (question.IsPending)
                            yield return new(ProviderStreamEventKind.UserQuestionRequired, "", UserQuestion: question);
                        string? answer = null;
                        try { answer = await question.TakeAnswerAsync(questionDeadline.Token); }
                        catch (OperationCanceledException) when (questionDeadline.IsCancellationRequested) { }
                        var replied = await ReplyToQuestionAsync(turnId, id, answer is { } result
                            ? "{\"id\":" + id + ",\"result\":" + result + "}"
                            : UserInputError(id, -32800, "User input was cancelled."));
                        answer = null;
                        questionState.RetireActive();
                        steering?.ApprovalHandled(turnId, id);
                        yield return new(ProviderStreamEventKind.UserQuestionResolved, replied ? "" : "retired", UserQuestion: question);
                        continue;
                    }
                    if (reuseCandidate && !matches) continue;
                    if (!IsApproval(method))
                    {
                        await connection.SendSerializedAsync(RpcUnsupported(id), ct);
                        continue;
                    }
                    // Only this exact file item may describe the native decision. Neither its metadata
                    // nor a neighboring command changes what the existing consent button authorizes.
                    var paths = method == FileApproval && matches && HasCurrentAuth() &&
                        body.Text("threadId") == threadId && body.Text("turnId") == turnId &&
                        body.Text("itemId") is { Length: > 0 and <= 512 } fileApprovalItem
                        ? fileChanges.GetValueOrDefault(fileApprovalItem) : null;
                    var approval = approvals.Begin(id, ToolName(method, body), DescribeApproval(method, body, paths));
                    if (approval is null)
                    {
                        if (matches) steering?.ApprovalHandled(turnId, id);
                        continue;
                    }
                    if (!matches || request.InteractionMode == InteractionMode.Plan || !CanApprove(method, body)) approval.Cancel();
                    else yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                    var decision = await approval.WaitAsync();
                    if (approvals.CanReply(id))
                        await SendApprovalReplyOnceAsync(
                            token => connection.SendSerializedAsync(BuildApprovalReply(id, method, body, decision), token),
                            output.Disconnected, ct);
                    if (matches) steering?.ApprovalHandled(turnId, id);
                    yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);
                    continue;
                }
                if (goal is not null && body.Text("threadId") == threadId && frame.RpcId() is null &&
                    method is "thread/goal/updated" or "thread/goal/cleared")
                {
                    goalActive = method == "thread/goal/updated" && body.Field("goal").Text("status") == "active";
                    continue;
                }
                if (method == "thread/tokenUsage/updated")
                {
                    if (HasCurrentAuth()) tokens.Observe(frame);
                    continue;
                }
                if (method == "account/rateLimits/updated")
                {
                    limitEvidence.ObserveSnapshot(body.Field("rateLimits"));
                    continue;
                }
                if (explicitStop.CanBeCanceled && method == "turn/started" && frame.RpcId() is null &&
                    body.Text("threadId") == threadId && body.Field("turn").Text("id") == turnId)
                {
                    nativeStartPending = false;
                    RetireQueuedStopOffer();
                }
                var eventTurn = body.Text("turnId") ?? (method == "turn/completed" ? body.Field("turn").Text("id") : null);
                var matchesThread = body.Text("threadId") == threadId &&
                    (eventTurn == turnId || !reuseCandidate && eventTurn is null);
                if (!reuseCandidate || matchesThread)
                    foreach (var orchestration in ProviderOrchestrationEvents.ParseCodex(line))
                    {
                        if (orchestration.Kind == ProviderStreamEventKind.Subagent &&
                            body.Text("threadId") == threadId && eventTurn == turnId && HasCurrentAuth())
                            tokens.ObserveSubagent();
                        yield return orchestration;
                    }
                if (!matchesThread) continue;
                if (method == "hook/completed")
                {
                    if (eventTurn == turnId && HasCurrentAuth() && ReadStoppedHookReason(body.Field("run")) is { } reason)
                        stoppedHookReason = reason;
                    continue;
                }
                if (method == "error" && eventTurn == turnId)
                {
                    limitEvidence.ObserveError(body);
                    if (retry.Observe(body, DateTimeOffset.UtcNow) is { } progress)
                        yield return new(ProviderStreamEventKind.ProviderRetryUpdated, "", ProviderRetry: progress);
                }
                if (eventTurn == turnId && ProviderTurnPlanProjection.TryParseCodex(method, body, threadId, turnId, out var plan))
                {
                    yield return new(ProviderStreamEventKind.PlanUpdated, "", Plan: plan);
                    continue;
                }
                var changedItem = body.Field("item");
                string? declinedReviewReason = null;
                if (eventTurn == turnId && HasCurrentAuth())
                {
                    if (method == "item/autoApprovalReview/completed" &&
                        ReadCommandReviewId(body, "targetItemId") is { } target &&
                        activeCommandReviews.TryGetValue(target, out var existing) && existing is null &&
                        ReadDeniedReviewReason(body.Field("review")) is { } reason)
                        activeCommandReviews[target] = reason;
                    if (changedItem.Text("type") == "commandExecution" &&
                        ReadCommandReviewId(changedItem, "id") is { } commandId)
                    {
                        if (method == "item/started" && activeCommandReviews.Count < 128)
                            activeCommandReviews.TryAdd(commandId, null);
                        if (method == "item/completed" && activeCommandReviews.Remove(commandId, out var priorReason) &&
                            changedItem.Text("status") == "declined")
                            declinedReviewReason = priorReason;
                    }
                }
                if (HasCurrentAuth() && eventTurn == turnId && frame.RpcId() is null &&
                    (method == "item/fileChange/patchUpdated" || (method == "item/started" && changedItem.Text("type") == "fileChange")))
                {
                    var itemId = method == "item/started" ? changedItem.Text("id") : body.Text("itemId");
                    var changes = method == "item/started" ? changedItem.Field("changes") : body.Field("changes");
                    if (itemId is { Length: > 0 and <= 512 } && !itemId.Any(char.IsControl))
                    {
                        if (DescribeFileApprovalChanges(changes) is { } described)
                        {
                            if (fileChanges.Count < 128 || fileChanges.ContainsKey(itemId))
                                fileChanges[itemId] = described;
                        }
                        else fileChanges.Remove(itemId); // Don't show a stale summary after an unusable newer snapshot.
                    }
                }
                if (method == "turn/completed")
                {
                    var result = body.Field("turn");
                    if (result.Text("id") != turnId) continue;
                    RetireSteering();
                    var completed = result.Text("status") == "completed";
                    if (completed && runningImages.Count > 0)
                    {
                        // An image item can finish just after turn/completed.
                        // Keep the UI stream open briefly, but never hang settlement.
                        using var imageDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        imageDeadline.CancelAfter(TimeSpan.FromSeconds(4));
                        while (runningImages.Count > 0 && !imageDeadline.IsCancellationRequested &&
                               await ReadLateImageFrameAsync(imageDeadline.Token) is { } imageLine)
                        {
                            var imageFrame = Parse(imageLine);
                            if (HasCurrentAuth()) tokens.Observe(imageFrame);
                            if (ObserveImage(imageFrame.Text("method"), imageFrame.Field("params")) is { } late)
                                yield return late;
                        }
                    }
                    if (goalActive && completed && !stopping && HasCurrentAuth())
                    {
                        var next = await ReadGoalContinuationAsync(threadId, turnId, earlyFrames);
                        if (next is not null)
                        {
                            turnId = next;
                            Volatile.Write(ref activeTurnId, turnId);
                            Volatile.Write(ref transportTerminal, 0);
                            fileChanges.Clear();
                            streamedItems.Clear();
                            if (watchReplies is not null) watchReplies = new();
                            yield return new(ProviderStreamEventKind.SessionIdentity, threadId, NativeTurnId: turnId);
                            continue;
                        }
                    }
                    var turnError = result.Field("error");
                    var failedAt = DateTimeOffset.UtcNow;
                    var usageLimit = eventTurn == turnId && result.Text("status") == "failed" && HasCurrentAuth()
                        ? limitEvidence.AtTerminal(turnError, failedAt) : null;
                    if (usageLimit is { NeedsAccountRead: true })
                    {
                        await ReadUsageLimitResetAsync();
                        usageLimit = HasCurrentAuth() ? limitEvidence.AtTerminal(turnError, failedAt) : null;
                    }
                    if (result.Text("status") == "failed" && retry.Fail(turnError) is { } failedRetry)
                        yield return new(ProviderStreamEventKind.ProviderRetryUpdated, "", ProviderRetry: failedRetry);
                    var reportedUsage = HasCurrentAuth() ? tokens.Report(completed) : null;
                    var eligibleHook = HasCurrentAuth() && result.Text("status") is ("interrupted" or "completed")
                        ? stoppedHookReason : null;
                    if (eligibleHook is not null)
                        yield return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallCompleted,
                            eligibleHook, "codex_hook_stop", ActivityId: "codex-hook-stop:" + turnId, Activity: ActivityKind.Tool)
                        {
                            ToolDisplayName = "Codex 钩子停止了操作"
                        };
                    yield return completed
                        ? (watchReplies is not null && HasCurrentAuth() && !stopping && eligibleHook is null
                            ? watchReplies.Complete(reportedUsage)
                            : new ProviderStreamEvent(ProviderStreamEventKind.Completed, "", CodexUsage: reportedUsage))
                        : new ProviderStreamEvent(ProviderStreamEventKind.Error, usageLimit?.SafeMessage ?? eligibleHook ??
                            (!questionState.HasQuestions ? turnError.Text("message") : null) ?? "Codex 未正常完成轮次。",
                            UsageLimit: usageLimit?.Limit, CodexUsage: reportedUsage, NativeTurnId: eventTurn)
                        {
                            ExplicitCodexStopConfirmed = interruptAccepted && eventTurn == turnId &&
                                result.Text("status") == "interrupted" && HasCurrentAuth()
                        };
                    if (goal is null && completed && runningImages.Count == 0 && reuseCandidate && HasCurrentAuth() && steering?.CanReturnToPool != false && questionState.CanReturnToPool)
                    {
                        if (useRetainedBridge)
                        {
                            if (Volatile.Read(ref bridgeAdmitted) != 0 && connection.IsThreadLoaded(threadId))
                            {
                                loadSettlement = NativeLoadSettlement.Retained;
                                settledNativeId = threadId;
                            }
                        }
                        else
                        {
                            loadSettlement = await TryUnloadCodexThreadAsync(connection, threadId, ct);
                            if (loadSettlement != NativeLoadSettlement.None) settledNativeId = threadId;
                        }
                    }
                    yield break;
                }
                if (changedItem.Text("type") == "imageView" && viewedImages is not null)
                {
                    if (viewedImages.Observe(frame, request, threadId, turnId,
                        !stopping && turnId == startup.TurnId && HasCurrentAuth()) is { } viewed) yield return viewed;
                    continue;
                }
                if (ObserveImage(method, body) is { } generated) yield return generated;
                if (changedItem.Text("type") == "contextCompaction" && (eventTurn != turnId || !HasCurrentAuth()))
                    continue;
                var ownsAssistantNotification = !stopping && !request.IsDelegated && hasLocalAuthority &&
                    request.Launch?.Remote is null &&
                    frame.Field("id").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
                    body.Text("threadId") == threadId && eventTurn == turnId && HasCurrentAuth();
                var assistantItemId = ownsAssistantNotification ? AssistantReplyItemId(method, body) : null;
                if (ProjectNotification(method, body, streamedItems) is { } item)
                {
                    // nativeCompact takes the separate, acknowledged thread/compact/start route.
                    // An automatic compaction item in an ordinary turn never gets this marker.
                    item = BindOwnedExplicitCompaction(item, nativeCompact && ownsAssistantNotification, turnId);
                    // The legacy path-only projection tolerates a missing turn ID;
                    // file contents require a currently owned local notification.
                    if (item.NativeFileChange is not null && (eventTurn != turnId || !HasCurrentAuth() ||
                        request.Launch?.Remote is not null || request.IsDelegated))
                        item = item with { NativeFileChange = null };
                    if (item.Activity == ActivityKind.FileEdit)
                        item = BindOwnedRecordedEdit(item, body.Text("threadId"), eventTurn, threadId, turnId,
                            !stopping && HasCurrentAuth() && request.Launch?.Remote is null && !request.IsDelegated);
                    if (assistantItemId is not null && item.Kind == ProviderStreamEventKind.TextDelta)
                        item = item with { OwnedAssistantItemId = assistantItemId, NativeTurnId = turnId };
                    if (ownsAssistantNotification && (changedItem.Text("type") is
                        "commandExecution" or "fileChange" or "mcpToolCall" or "dynamicToolCall" or "webSearch") &&
                        (item.Kind is ProviderStreamEventKind.ToolCallStarted or ProviderStreamEventKind.ToolCallCompleted))
                        item = item with
                        {
                            IsOwnedAssistantContinuationWork = true,
                            NativeTurnId = turnId,
                            // Only the admitted local notification can distinguish an explicitly
                            // empty string from absent, null, malformed or generic tool text.
                            IsOwnedCodexExplicitEmptyCommandStart = method == "item/started" &&
                                changedItem.Text("type") == "commandExecution" &&
                                changedItem.Text("status") == "inProgress" &&
                                item.ActivityId is { Length: > 0 and <= 512 } commandId &&
                                !string.IsNullOrWhiteSpace(commandId) && !commandId.Any(char.IsControl) &&
                                changedItem.Field("id") is { ValueKind: JsonValueKind.String } rawId &&
                                rawId.GetString() == commandId &&
                                changedItem.Field("type").ValueKind == JsonValueKind.String &&
                                changedItem.Field("status").ValueKind == JsonValueKind.String &&
                                changedItem.Field("command") is { ValueKind: JsonValueKind.String } command &&
                                command.GetString() == "" &&
                                changedItem.EnumerateObject().Count(field => field.NameEquals("id")) == 1 &&
                                changedItem.EnumerateObject().Count(field => field.NameEquals("type")) == 1 &&
                                changedItem.EnumerateObject().Count(field => field.NameEquals("status")) == 1 &&
                                changedItem.EnumerateObject().Count(field => field.NameEquals("command")) == 1
                        };
                    yield return declinedReviewReason is null ? item : item with { Detail = declinedReviewReason };
                }
                if (assistantItemId is not null && method == "item/completed")
                    yield return new ProviderStreamEvent(ProviderStreamEventKind.OwnedAssistantMessageCompleted, "",
                        NativeTurnId: turnId) { OwnedAssistantItemId = assistantItemId };
            }
            RetireSteering();
            ct.ThrowIfCancellationRequested();
            if (stopping && !HasCurrentAuth()) yield break;
            if (stopExpired)
            {
                yield return new(ProviderStreamEventKind.Error, "Codex 未确认中断，已结束本地连接。");
                yield break;
            }
            // EOF is terminal for this turn even when the process still has other streams open.
            // Let the existing release path retire the connection; stderr can contain credentials or paths.
            var exit = process.HasExited ? $"（退出码 {process.ExitCode}）" : "";
            yield return new(ProviderStreamEventKind.Error,
                $"Codex App Server 在返回结果前断开{exit}。请重试；如果仍失败，请检查 Codex 日志。");
        }
        finally
        {
            RetireSteering();
            RetireQueuedStopOffer();
            if (goalActive && activeThreadId is { } goalThread && HasCurrentAuth() && !output.Disconnected.IsCancellationRequested)
            {
                using var pause = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await GoalRpcAsync(goalThread, "thread/goal/set", ",\"status\":\"paused\"", new(), pause.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
                {
                    Trace.TraceWarning("Could not confirm that Codex paused the goal.");
                }
            }
            questionState.RetireActive();
            connection.Observe(null);
            connection.Bridge?.End();
            approvals.Close();
            await stop.DisposeAsync();
            await ReleaseLiveAsync(connection, scope, request.ConversationOwnerId,
                ct.IsCancellationRequested || !HasCurrentAuth() ? null : settledNativeId, loadSettlement);
        }

        void RetireSteering()
        {
            steering?.Retire();
            if (!steerRegistered) return;
            steerRegistered = false;
            request.RegisterNativeSteer!(null);
        }

        async Task<bool> ReplyToQuestionAsync(string turn, string id, string frame)
        {
            if (!questionState.CanReply(turn, id) || !HasCurrentAuth() || approvalsLifetime.IsCancellationRequested)
                return false;
            using var writeDeadline = CancellationTokenSource.CreateLinkedTokenSource(approvalsLifetime.Token);
            writeDeadline.CancelAfter(TimeSpan.FromSeconds(5));
            var acquired = false;
            try
            {
                await connection.Writes.WaitAsync(writeDeadline.Token);
                acquired = true;
                if (!questionState.CanReply(turn, id) || !HasCurrentAuth()) return false;
                await SendAsync(writer, frame, writeDeadline.Token);
                return true;
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException)
            {
                // A failed flush is ambiguous. Retire the connection and never replay this frame.
                questionState.UnprovenWrite();
                connection.Stop();
                return false;
            }
            finally { if (acquired) connection.Writes.Release(); }
        }

        bool HasCurrentAuth() => IsCurrentInstanceGeneration(request.Selection.InstanceId, instanceGeneration) &&
            (managedHome is null || ProviderSetup.CodexManagedAuthEpoch(managedHome) == authEpoch);

        async Task<JsonElement> GoalRpcAsync(string thread, string method, string fields, Queue<string> buffered, CancellationToken token)
        {
            if (!HasCurrentAuth()) throw new InvalidOperationException("Codex 登录状态已变化。");
            var rpcId = connection.RequestId();
            await SendAsync(writer, Request(rpcId, method, "{\"threadId\":" + Quote(thread) + fields + "}"), token);
            return await ReadReplyAsync(output, writer, approvals, rpcId, token, buffered, redactProviderError: true);
        }

        async Task<string?> ReadGoalContinuationAsync(string thread, string previousTurn, Queue<string> buffered)
        {
            // Only adopt a turn started by this goal on its dedicated connection.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, explicitStop);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                while ((buffered.TryDequeue(out var queued) ? queued : await output.ReadAsync(deadline.Token)) is { } line)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var frame = Parse(line);
                    var body = frame.Field("params");
                    if (!HasCurrentAuth() || body.Text("threadId") != thread || frame.RpcId() is not null) continue;
                    var method = frame.Text("method");
                    if (method == "thread/goal/cleared" ||
                        method == "thread/goal/updated" && body.Field("goal").Text("status") != "active")
                    {
                        goalActive = false;
                        return null;
                    }
                    if (method == "turn/started" && body.Field("turn").Text("id") is { } turn &&
                        turn != previousTurn && ProviderOrchestrationEvents.IsSessionId(turn)) return turn;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            return null;
        }

        async Task<string> ReadCompactionTurnAsync(string threadId, Queue<string> buffered, CancellationToken token)
        {
            var waiting = new Queue<string>(buffered);
            buffered.Clear();
            while ((waiting.TryDequeue(out var queued) ? queued : await output.ReadAsync(token)) is { } line)
            {
                token.ThrowIfCancellationRequested();
                var frame = Parse(line);
                var method = frame.Text("method");
                var body = frame.Field("params");
                if (method == "turn/started" && frame.RpcId() is null && body.Text("threadId") == threadId &&
                    body.Field("turn").Text("id") is { } turn && ProviderOrchestrationEvents.IsSessionId(turn))
                {
                    while (waiting.TryDequeue(out var remainder)) buffered.Enqueue(remainder);
                    return turn;
                }
                if (method is not null && body.Text("threadId") == threadId)
                {
                    if (buffered.Count + waiting.Count >= 64)
                        throw new IOException("Codex 返回压缩轮次 ID 前的消息过多。");
                    buffered.Enqueue(line);
                }
            }
            throw new EndOfStreamException("Codex 未返回上下文压缩轮次。");
        }

        async Task<(string? ThreadId, string? TurnId, string? Failure)> StartTurnAsync(
            CodexPolicy policy, Queue<string> earlyFrames, Queue<string> earlyMcpStartup)
        {
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct);
            setup.CancelAfter(_startupDeadline);
            using var initialize = CancellationTokenSource.CreateLinkedTokenSource(setup.Token);
            initialize.CancelAfter(InitializeLimit);
            var setupToken = setup.Token;
            var stage = "初始化";
            try
            {
                if (!connection.Initialized)
                {
                    var initializeId = connection.RequestId();
                    await SendAsync(writer, Request(initializeId, "initialize", CodexAppServerStartup.InitializeParams), initialize.Token);
                    var initialized = await ReadReplyAsync(output, writer, approvals, initializeId, initialize.Token, redactProviderError: reuseCandidate);
                    supportsPlanMode = SupportsScopedCodexTurns(initialized);
                    if (reuseCandidate && !supportsPlanMode)
                        throw new CodexScopedAppServerUnavailableException();
                    await SendAsync(writer, "{\"method\":\"initialized\"}", initialize.Token);
                    connection.Initialized = true;
                }
                if (!HasCurrentAuth()) return (null, null, "Codex 登录状态已变化，请重新发起请求。");
                var resume = ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId);
                stage = resume ? "恢复会话" : "创建会话";
                var model = string.IsNullOrWhiteSpace(request.Selection.ModelId) ? "" : ",\"model\":" + Quote(request.Selection.ModelId);
                string threadId;
                if (useRetainedBridge && connection.IsThreadLoaded(request.ResumeSessionId))
                {
                    threadId = request.ResumeSessionId!;
                }
                else
                {
                    var orchestrator = request.Orchestrator;
                    if (useRetainedBridge)
                    {
                        // A retained bridge can only ever serve one exact native thread.
                        // Do not retry this route with a different thread on an already-used bridge.
                        if (connection.Bridge is not null)
                            return (null, null, "Codex 原生线程已卸载，未发送消息。请重试。");
                        try { connection.Bridge = _createRetainedBridge(request.CodexOrchestrator!); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
                        {
                            // No thread or prompt has been sent. The legacy per-run bridge remains available.
                            throw new CodexScopedAppServerUnavailableException();
                        }
                        orchestrator = orchestrator! with { Arguments = [.. orchestrator.Arguments[..^1], connection.Bridge.Name] };
                    }
                    var scopedMcp = reuseCandidate
                        ? ",\"config\":{\"mcp_servers.libercode\":" + orchestrator!.AsStdioJson() + "}"
                        : "";
                    var thread = "{\"cwd\":" + Quote(request.WorkingDirectory) + policy.ApprovalFields + ",\"sandbox\":" + Quote(policy.SandboxMode) + model +
                        (resume ? ",\"threadId\":" + Quote(request.ResumeSessionId!) : "") +
                        (resume && reuseCandidate ? ",\"excludeTurns\":true" : "") + scopedMcp + "}";
                    var threadRequestId = connection.RequestId();
                    await SendAsync(writer, Request(threadRequestId, resume ? "thread/resume" : "thread/start", thread), setupToken);
                    var loaded = await ReadReplyAsync(output, writer, approvals, threadRequestId, setupToken,
                        redactProviderError: reuseCandidate || request.ManualCodexResume is not null,
                        earlyMcpStartup: earlyMcpStartup,
                        exactManualResumeThread: resume && hasLocalAuthority && !request.IsDelegated &&
                            request.ManualCodexResume is not null && ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId)
                            ? request.ResumeSessionId : null);
                    var loadedId = loaded.Field("thread").Text("id");
                    if (request.ManualCodexResume is not null && loadedId != request.ResumeSessionId)
                    {
                        startupRefusal = ProviderResumeRefusal.CodexManualNativeIdentityChanged;
                        return (null, null, "Codex 返回了不匹配的会话 ID，未发送消息。");
                    }
                    threadId = loadedId ?? throw new InvalidOperationException("Codex 未返回会话 ID。");
                    if (resume && threadId != request.ResumeSessionId ||
                        hasLocalAuthority && (!ProviderOrchestrationEvents.IsSessionId(threadId) ||
                            !ClaimNativeOwner(request, threadId, instanceGeneration, requireUnbound: reuseCandidate && !resume)))
                        throw new InvalidOperationException("Codex 返回了不匹配的会话 ID，未发送消息。");
                    if (useRetainedBridge) connection.MarkLoaded(threadId);
                }
                Volatile.Write(ref activeThreadId, threadId);
                if (nativeCompact)
                {
                    stage = "启动上下文压缩";
                    if (!HasCurrentAuth()) return (null, null, "Codex 登录状态已变化，请重新发起请求。");
                    var compactId = connection.RequestId();
                    await SendAsync(writer, Request(compactId, "thread/compact/start",
                        "{\"threadId\":" + Quote(threadId) + "}"), setupToken);
                    await ReadReplyAsync(output, writer, approvals, compactId, setupToken, earlyFrames, redactProviderError: true);
                    var compactTurn = await ReadCompactionTurnAsync(threadId, earlyFrames, setupToken);
                    if (!HasCurrentAuth()) return (null, null, "Codex 登录状态已变化，请重新发起请求。");
                    Volatile.Write(ref activeTurnId, compactTurn);
                    return (threadId, compactTurn, null);
                }

                string? goalPrompt = null;
                if (goal is not null)
                {
                    stage = "设置目标";
                    (goalReply, goalPrompt) = await goal.PrepareAsync((method, fields) =>
                        GoalRpcAsync(threadId, method, fields, earlyFrames, setupToken));
                    if (goalReply is not null) return (threadId, null, null);
                }
                var effort = request.Selection.Effort.ToLowerInvariant();
                var effortField = effort is "none" or "minimal" or "low" or "medium" or "high" or "xhigh" ? ",\"effort\":" + Quote(effort) : "";
                var input = request.ManualCodexResume is not null ? "[]" : BuildInput(goalPrompt is null ? request : request with { Prompt = goalPrompt });
                var collaboration = supportsPlanMode && request.InteractionMode == InteractionMode.Plan &&
                    request.Launch?.Remote is null && !request.IsDelegated && model.Length != 0
                    ? ",\"collaborationMode\":{\"mode\":\"plan\",\"settings\":{" + model[1..] + "}}"
                    : "";
                var turn = "{\"threadId\":" + Quote(threadId) + ",\"input\":" + input + model + effortField +
                    ServiceTierField(request.Selection.ServiceTier) + policy.ApprovalFields + ",\"sandboxPolicy\":" + policy.SandboxPolicy + collaboration + "}";
                if (!HasCurrentAuth()) return (null, null, "Codex 登录状态已变化，请重新发起请求。");
                if (request.ManualCodexResume is not null && request.ConfirmManualCodexResume?.Invoke() != true)
                {
                    startupRefusal = ProviderResumeRefusal.CodexManualAuthorizationChanged;
                    return (null, null, "原 Codex 会话的归属或权限已变更，未发送消息。");
                }
                if (request.StartupBoundary is { } beforePrompt)
                {
                    if (!await beforePrompt.BeforeFirstPromptWrite(setupToken) || setupToken.IsCancellationRequested)
                    {
                        // No SendAsync was entered. Only this known pre-write
                        // path may revoke the durable may-have-written fence.
                        await beforePrompt.AbandonBeforePhysicalWrite();
                        setupToken.ThrowIfCancellationRequested();
                        return (null, null, "启动归属已变更，未发送提示。");
                    }
                }
                else setupToken.ThrowIfCancellationRequested();
                stage = "启动轮次";
                var turnRequestId = connection.RequestId();
                if (useRetainedBridge) Volatile.Write(ref pendingTurnRequest, turnRequestId);
                await SendAsync(writer, Request(turnRequestId, "turn/start", turn), setupToken);
                var result = await ReadReplyAsync(output, writer, approvals, turnRequestId, setupToken, earlyFrames, redactProviderError: reuseCandidate);
                var turnId = result.Field("turn").Text("id") ?? throw new InvalidOperationException("Codex 未返回轮次 ID。");
                if (request.StartupBoundary is { } accepted && !await accepted.OnProviderAcceptedPrompt(setupToken))
                    return (null, null, "Codex 已应答，但无法确认本机启动回执。不会自动重发。");
                if (goal is not null && !explicitStop.IsCancellationRequested)
                {
                    var activated = await GoalRpcAsync(threadId, "thread/goal/set", ",\"status\":\"active\"", earlyFrames, setupToken);
                    goalActive = activated.Field("goal").Text("status") == "active";
                }
                nativeStartPending = result.Field("turn").Field("startedAt").ValueKind == JsonValueKind.Null;
                Volatile.Write(ref activeTurnId, turnId);
                return (threadId, turnId, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                (setup.IsCancellationRequested || (stage == "初始化" && initialize.IsCancellationRequested)))
            {
                return (null, null, $"Codex App Server 在{stage}阶段响应超时。");
            }
            catch (CodexManualLoadRejectedException error)
            {
                ct.ThrowIfCancellationRequested();
                if (!HasCurrentAuth() || request.ConfirmManualCodexResume?.Invoke() != true)
                {
                    startupRefusal = ProviderResumeRefusal.CodexManualAuthorizationChanged;
                    return (null, null, "原 Codex 会话的归属或权限已变更，未发送消息。");
                }
                if (error.InUse)
                {
                    startupRefusal = ProviderResumeRefusal.CodexManualNativeThreadInUse;
                    return (null, null, "此会话正在另一个 Codex 客户端中使用。关闭另一客户端中的会话后可重试；未发送消息。");
                }
                return (null, null, "Codex App Server 拒绝了会话请求。");
            }
            catch (IOException exception) when (exception is EndOfStreamException || process.HasExited)
            {
                ct.ThrowIfCancellationRequested();
                // stdout can close before waitpid publishes the exit code. Do not
                // let a process retaining stderr delay this error indefinitely.
                using var exit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                exit.CancelAfter(TimeSpan.FromMilliseconds(250));
                try { await process.WaitForExitAsync(exit.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return (null, null, $"Codex App Server 在{stage}阶段关闭了连接。");
                }
                return (null, null, $"Codex App Server 在{stage}阶段退出（退出码 {process.ExitCode}）。");
            }
        }
    }

    private static bool ConflictsWithAppServer(string arg) => arg.Split('=', 2)[0] is "--" or "--ask-for-approval" or "-a" or
        "--sandbox" or "-s" or "--full-auto" or "--dangerously-bypass-approvals-and-sandbox" or "--yolo" or "--listen" ||
        arg.StartsWith("-a", StringComparison.Ordinal) || arg.StartsWith("-s", StringComparison.Ordinal) ||
        arg.Contains("approval_policy=", StringComparison.Ordinal) || arg.Contains("sandbox_mode=", StringComparison.Ordinal) ||
        arg.Contains("approvals_reviewer=", StringComparison.Ordinal);

    internal sealed record CodexPolicy(string SandboxMode, string SandboxPolicy, string ApprovalFields);

    internal static CodexPolicy ResolvePolicy(ProviderTurnRequest request)
    {
        var plan = request.InteractionMode == InteractionMode.Plan;
        var mode = request.RuntimeMode;
        var sandbox = plan || mode == RuntimeMode.ApprovalRequired ? "read-only"
            : mode == RuntimeMode.FullAccess ? "danger-full-access" : "workspace-write";
        var policy = sandbox switch
        {
            "read-only" => "{\"type\":\"readOnly\"}",
            "danger-full-access" => "{\"type\":\"dangerFullAccess\"}",
            _ => "{\"type\":\"workspaceWrite\",\"networkAccess\":false}"
        };
        if (sandbox == "workspace-write" && request.AdditionalWorkingDirectories is { Count: > 0 } extra)
            policy = policy[..^1] + ",\"writableRoots\":[" + string.Join(',', extra.Select(Quote)) + "]}";
        var approval = plan ? "never" : mode == RuntimeMode.ApprovalRequired ? "untrusted" : "on-request";
        // Codex validates these overrides against managed requirements. Surface its rejection if they are forbidden.
        return new(sandbox, policy, ",\"approvalPolicy\":" + Quote(approval) + ",\"approvalsReviewer\":\"user\"");
    }

    private static string BuildInput(ProviderTurnRequest request)
    {
        var files = request.Attachments ?? [];
        var prompt = ProviderAttachmentInput.WithFilePaths(request.Prompt, files.Where(file => !file.IsImage));
        var items = new List<string> { "{\"type\":\"text\",\"text\":" + Quote(prompt.Length == 0 ? "Describe the attached image(s)." : prompt) + "}" };
        items.AddRange(files.Where(file => file.IsImage).Select(file => "{\"type\":\"localImage\",\"path\":" + Quote(file.FilePath) + "}"));
        return "[" + string.Join(',', items) + "]";
    }

    private static string Request(int id, string method, string body) =>
        "{\"id\":" + id + ",\"method\":" + Quote(method) + ",\"params\":" + body + "}";

    private sealed class CodexManualLoadRejectedException(bool inUse) : IOException
    {
        internal bool InUse { get; } = inUse;
    }

    private static async Task<JsonElement> ReadReplyAsync(ProviderLineReader output, StreamWriter writer, ProviderApprovals approvals,
        int id, CancellationToken ct,
        Queue<string>? earlyFrames = null, bool redactProviderError = false, Queue<string>? earlyMcpStartup = null,
        string? exactManualResumeThread = null)
    {
        while (await output.ReadAsync(ct) is { } line)
        {
            var frame = Parse(line);
            if (frame.IsResponse(id))
            {
                if (exactManualResumeThread is not null)
                {
                    var result = frame.Field("result");
                    var error = frame.Field("error");
                    if (result.ValueKind != JsonValueKind.Object || error.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                    {
                        var code = error.Field("code");
                        var writerBusy = result.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
                            code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var numeric) && numeric == -32600 &&
                            error.Text("message") == $"thread {exactManualResumeThread} already has an active writer";
                        throw new CodexManualLoadRejectedException(writerBusy);
                    }
                }
                if (frame.Field("result").ValueKind == JsonValueKind.Object) return frame.Field("result");
                throw new InvalidOperationException(redactProviderError ? "Codex App Server 拒绝了会话请求。" :
                    frame.Field("error").Text("message") ?? "Codex App Server 拒绝了会话请求。");
            }
            if (earlyMcpStartup is not null && frame.Text("method") == McpStartupStatus &&
                frame.Field("id").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                if (earlyMcpStartup.Count < 32) earlyMcpStartup.Enqueue(line);
                continue;
            }
            if (earlyFrames is not null && frame.Text("method") is not null)
            {
                if (earlyFrames.Count >= (redactProviderError ? 64 : 4096))
                    throw new IOException("Codex 返回轮次 ID 前的消息过多。");
                earlyFrames.Enqueue(line);
            }
            else if (!redactProviderError && frame.RpcId() is { } incoming && frame.Text("method") is { } method &&
                approvals.Begin(incoming, "", "") is { } pending)
            {
                pending.Cancel();
                await SendAsync(writer, IsApproval(method) ? BuildApprovalReply(incoming, method, frame.Field("params"), ProviderApprovalDecision.Cancelled)
                    : RpcUnsupported(incoming), ct);
            }
        }
        throw new EndOfStreamException("Codex App Server 在握手完成前断开。");
    }

    private static CodexAsyncQuestion? DecodeAsyncCodexQuestion(JsonElement item, string threadId, string turnId)
    {
        if (item.Text("id") is not { Length: > 0 and <= 128 } itemId ||
            !ProviderOrchestrationEvents.IsSessionId(itemId) ||
            item.Field("questions") is not { ValueKind: JsonValueKind.Array } questions ||
            questions.GetArrayLength() is < 1 or > 4) return null;
        var parsed = new List<CodexAsyncQuestionItem>(questions.GetArrayLength());
        foreach (var entry in questions.EnumerateArray())
        {
            if (Clean(entry.Field("title"), 256) is not { } title ||
                entry.Field("options") is not { ValueKind: JsonValueKind.Array } options ||
                options.GetArrayLength() is < 1 or > 8) return null;
            var labels = new List<string>(options.GetArrayLength());
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var option in options.EnumerateArray())
            {
                if (Clean(option, 128) is not { } label || !unique.Add(label)) return null;
                labels.Add(label);
            }
            parsed.Add(new(title, labels.AsReadOnly()));
        }
        return new(threadId, turnId, itemId, parsed.AsReadOnly());

        static string? Clean(JsonElement value, int limit) =>
            value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text &&
            text.Length <= limit && !string.IsNullOrWhiteSpace(text) &&
            !text.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
                ? text : null;
    }

    private const string McpStartupStatus = "mcpServer/startupStatus/updated";
    private const string UserInputRequest = "item/tool/requestUserInput";
    private static string UserInputError(string id, int code, string message) =>
        "{\"id\":" + id + ",\"error\":{\"code\":" + code + ",\"message\":" + Quote(message) + "}}";

    private sealed class CodexQuestionState
    {
        private const int Limit = 128;
        private readonly Lock _sync = new();
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private readonly HashSet<string> _resolved = new(StringComparer.Ordinal);
        private readonly HashSet<string> _terminals = new(StringComparer.Ordinal);
        private (string Turn, ProviderUserQuestion Question)? _active;
        private bool _overflow, _unproven;

        internal bool CanReturnToPool { get { lock (_sync) return !_overflow && !_unproven; } }
        internal bool IsOverflowed { get { lock (_sync) return _overflow; } }
        internal bool HasQuestions { get { lock (_sync) return _seen.Count != 0; } }

        internal bool TryClaim(string turn, string id)
        {
            lock (_sync)
            {
                if (_seen.Count >= Limit) Overflow();
                return !_overflow && _seen.Add(id) && !_terminals.Contains(turn) && !_resolved.Contains(id);
            }
        }

        internal bool TryActivate(string turn, ProviderUserQuestion question)
        {
            lock (_sync)
            {
                if (!CanReply(turn, question.WireId)) return false;
                _active = (turn, question);
                return true;
            }
        }

        internal bool CanReply(string turn, string id)
        {
            lock (_sync) return !_overflow && !_terminals.Contains(turn) && !_resolved.Contains(id);
        }

        internal void ObserveResolved(string id)
        {
            lock (_sync)
            {
                if (_resolved.Count >= Limit) Overflow();
                else _resolved.Add(id);
                if (_active?.Question.WireId == id) _active?.Question.Retire();
            }
        }

        internal void ObserveTerminal(string turn)
        {
            lock (_sync)
            {
                if (_terminals.Count >= Limit) Overflow();
                else _terminals.Add(turn);
                if (_active?.Turn == turn) _active?.Question.Retire();
            }
        }

        internal void RetireActive()
        {
            lock (_sync)
            {
                _active?.Question.Retire();
                _active = null;
            }
        }

        internal void UnprovenWrite() { lock (_sync) _unproven = true; }

        private void Overflow()
        {
            _overflow = true;
            _active?.Question.Retire();
        }
    }

    private const string CommandApproval = "item/commandExecution/requestApproval";
    private const string FileApproval = "item/fileChange/requestApproval";
    private const string PermissionApproval = "item/permissions/requestApproval";
    private const string McpApproval = "mcpServer/elicitation/request";

    private static bool IsApproval(string method) => method is CommandApproval or FileApproval or PermissionApproval or McpApproval;

    private static bool CanApprove(string method, JsonElement body) => method switch
    {
        PermissionApproval => body.Field("permissions").ValueKind == JsonValueKind.Object,
        FileApproval => body.Text("itemId") is { Length: > 0 } && string.IsNullOrEmpty(body.Text("grantRoot")),
        McpApproval => body.Text("mode") == "form" && body.Field("requestedSchema").Field("properties") is { ValueKind: JsonValueKind.Object } properties &&
            !properties.EnumerateObject().Any(),
        _ => body.Text("itemId") is { Length: > 0 }
    };

    private static string ToolName(string method, JsonElement body) => method switch
    {
        CommandApproval => "Codex · Shell", FileApproval => "Codex · File change",
        PermissionApproval => "Codex · Permissions", _ => body.Text("serverName") ?? "Codex · MCP"
    };

    private static string? DescribeFileApprovalChanges(JsonElement changes)
    {
        if (changes.ValueKind != JsonValueKind.Array || changes.GetArrayLength() is 0 or > 256)
            return null;

        var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var totalLength = 0;
        foreach (var change in changes.EnumerateArray())
        {
            if (change.Text("path") is not { } path || !ValidDisplayPath(path)) return null;
            var kind = change.Field("kind");
            var operation = kind.Text("type");
            if (operation is not ("add" or "update" or "delete")) return null;
            var text = operation + " " + path;
            if (operation == "update")
            {
                var move = kind.Field("move_path");
                if (move.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    if (move.ValueKind != JsonValueKind.String || !ValidDisplayPath(move.GetString()))
                        return null;
                    text += " -> " + move.GetString();
                }
            }

            totalLength += text.Length + 1;
            if (totalLength > 32_768 || !rows.TryAdd(path, text)) return null;
        }
        return string.Join("\n", rows.Values);

        static bool ValidDisplayPath(string? path) => path is { Length: > 0 and <= 4096 } &&
            !string.IsNullOrWhiteSpace(path) && !path.Any(char.IsControl);
    }

    private static string DescribeApproval(string method, JsonElement body, string? paths) => method switch
    {
        CommandApproval => string.Join("\n", new[] { body.Text("command"), body.Text("cwd"), body.Text("reason"), body.Field("commandActions").Describe(),
            body.Field("networkApprovalContext").Describe(), body.Field("proposedNetworkPolicyAmendments").Describe() }
            .Where(value => !string.IsNullOrWhiteSpace(value))),
        FileApproval => string.Join("\n", new[] { paths, body.Text("reason"), body.Text("grantRoot") }.Where(value => !string.IsNullOrWhiteSpace(value))),
        PermissionApproval => "Codex · current turn\n" + body.Field("permissions").Describe(),
        McpApproval => body.Text("message") ?? body.Describe(),
        _ => body.Describe()
    };

    internal static string BuildApprovalReply(string id, string method, JsonElement body, ProviderApprovalDecision decision)
    {
        var allowed = decision == ProviderApprovalDecision.AllowOnce;
        var choice = decision switch { ProviderApprovalDecision.AllowOnce => "accept", ProviderApprovalDecision.Deny => "decline", _ => "cancel" };
        var result = method switch
        {
            PermissionApproval => "{\"scope\":\"turn\",\"permissions\":" + (allowed ? body.Field("permissions").GetRawText() : "{}") + "}",
            McpApproval => "{\"action\":" + Quote(choice) + (allowed ? ",\"content\":{}" : "") + "}",
            _ => "{\"decision\":" + Quote(choice) + "}"
        };
        return RpcResult(id, result);
    }

    private static void ObserveResolved(string line, ProviderApprovals approvals, string? threadId, string? turnId)
    {
        if (!line.Contains("serverRequest/resolved", StringComparison.Ordinal) && !line.Contains("turn/completed", StringComparison.Ordinal)) return;
        var frame = Parse(line);
        var body = frame.Field("params");
        // The native request ID alone is not enough to resolve an approval in another thread.
        if (threadId is not null && frame.Text("method") == "serverRequest/resolved" &&
            body.Text("threadId") == threadId && FormatRpcId(body.Field("requestId")) is { } id)
            approvals.Cancel(id);
        if (turnId is not null && frame.Text("method") == "turn/completed" && body.Text("threadId") == threadId &&
            body.Field("turn").Text("id") == turnId) approvals.Close();
    }

    private static string? ReadStoppedHookReason(JsonElement run)
    {
        if (run.Text("status") != "stopped" || run.Field("entries") is not { ValueKind: JsonValueKind.Array } entries)
            return null;
        foreach (var entry in entries.EnumerateArray().Take(32))
        {
            if (entry.Text("kind") != "stop" || entry.Text("text") is not { Length: > 0 and <= 4096 } text) continue;
            var bounded = TimelineToolOutput.RetainTail(text, maxCharacters: 512, maxLines: 4)?.Trim();
            if (!string.IsNullOrWhiteSpace(bounded)) return bounded;
        }
        return null;
    }

    private static string? ReadCommandReviewId(JsonElement body, string property)
    {
        var id = body.Field(property);
        return id is { ValueKind: JsonValueKind.String } && JsonMarshal.GetRawUtf8Value(id).Length <= 256 * 6 + 2 &&
            id.GetString() is { Length: > 0 and <= 256 } text && !text.Any(char.IsControl) ? text : null;
    }

    private static string? ReadDeniedReviewReason(JsonElement review)
    {
        if (review.Text("status") != "denied") return null;
        var rationale = review.Field("rationale");
        if (rationale.ValueKind != JsonValueKind.String || JsonMarshal.GetRawUtf8Value(rationale).Length > 4096 * 6 + 2 ||
            rationale.GetString() is not { Length: > 0 and <= 4096 } text ||
            text.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')))
            return null;
        var bounded = TimelineToolOutput.RetainTail(text.Trim(), maxCharacters: 512, maxLines: 4);
        return string.IsNullOrEmpty(bounded) ? null : bounded;
    }

    private static ProviderNativeFileChange? RecordedCodexFile(JsonElement changes, string[] paths)
    {
        if (changes.GetArrayLength() != 1 || paths is not [var file] ||
            file.Length is 0 or > TimelineToolOutput.MaximumPathCharacters) return null;
        var change = changes[0];
        var kind = change.Field("kind");
        var operation = kind.Text("type");
        var diff = change.Field("diff");
        if (operation is not ("add" or "delete" or "update") || diff.ValueKind != JsonValueKind.String ||
            JsonMarshal.GetRawUtf8Value(diff).Length > RecordedEditDiff.MaximumFileCharacters * 6 + 2) return null;
        string? content, destination = null;
        try
        {
            content = diff.GetString();
            var move = kind.Field("move_path");
            if (move.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                if (operation != "update" || move.ValueKind != JsonValueKind.String ||
                    JsonMarshal.GetRawUtf8Value(move).Length > TimelineToolOutput.MaximumPathCharacters * 6 + 2 ||
                    move.GetString() is not { Length: > 0 and <= TimelineToolOutput.MaximumPathCharacters } target ||
                    string.IsNullOrWhiteSpace(target) || target.Any(char.IsControl)) return null;
                destination = target;
            }
        }
        catch (InvalidOperationException) { return null; } // malformed escaped UTF-16
        if (content is null || !(RecordedEditDiff.CanDisplayWholeFile(content) ||
            operation == "add" && RecordedEditDiff.CanDisplayTruncatedAdd(content))) return null;
        if (operation == "update")
            return content.StartsWith("@@ ", StringComparison.Ordinal)
                ? new(file, null, null, content) { Operation = ProviderNativeFileOperation.Update, MovePath = destination }
                : null;
        return operation == "add"
            ? new(file, null, content, null) { Operation = ProviderNativeFileOperation.Add }
            : new(file, content, null, null) { Operation = ProviderNativeFileOperation.Delete };
    }

    internal static ProviderStreamEvent BindOwnedRecordedEdit(ProviderStreamEvent item, string? sourceThread,
        string? sourceTurn, string activeThread, string activeTurn, bool ownsLocalExecution) =>
        item with
        {
            // Missing native identity can still display a legacy activity label,
            // but it can never acquire a selectable live review target.
            IsOwnedCodexRecordedEdit = ownsLocalExecution && sourceThread is { Length: > 0 } &&
                sourceThread == activeThread && sourceTurn is { Length: > 0 } && sourceTurn == activeTurn &&
                item is { Activity: ActivityKind.FileEdit, ToolName: "file_change",
                    Kind: ProviderStreamEventKind.ToolCallStarted or ProviderStreamEventKind.ToolCallCompleted }
        };

    private static string? AssistantReplyItemId(string method, JsonElement body)
    {
        var item = body.Field("item");
        var id = method == "item/agentMessage/delta" ? body.Text("itemId")
            : method == "item/completed" && item.Text("type") == "agentMessage" &&
                item.Text("delivery") != "async" && item.Text("phase") != "final_answer" ? item.Text("id") : null;
        return id is { Length: > 0 and <= 512 } && !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl) ? id : null;
    }

    internal static ProviderStreamEvent BindOwnedExplicitCompaction(
        ProviderStreamEvent item, bool acceptedOwnedCompact, string turnId) =>
        acceptedOwnedCompact && item is
        {
            ToolName: "context_compaction", Activity: ActivityKind.Tool,
            Kind: ProviderStreamEventKind.ToolCallStarted or ProviderStreamEventKind.ToolCallCompleted
        } && item.ActivityId?.StartsWith("codex-compaction:", StringComparison.Ordinal) == true
            ? item with { IsOwnedExplicitCodexCompaction = true, NativeTurnId = turnId }
            : item;

    internal static ProviderStreamEvent? ProjectNotification(string method, JsonElement body, HashSet<string> streamed)
    {
        if (method == "item/agentMessage/delta" && body.Text("delta") is { } delta && body.Text("itemId") is { } id)
            return new(ProviderStreamEventKind.TextDelta, delta, StartsMessage: streamed.Add(id));
        if (method == "item/reasoning/summaryTextDelta" && body.Text("delta") is { } thought)
            return new(ProviderStreamEventKind.ReasoningDelta, thought, ActivityId: body.Text("itemId"));
        if (method is not ("item/started" or "item/completed")) return null;
        var item = body.Field("item");
        var itemId = item.Text("id");
        var complete = method == "item/completed";
        var kind = complete ? ProviderStreamEventKind.ToolCallCompleted : ProviderStreamEventKind.ToolCallStarted;
        switch (item.Text("type"))
        {
            case "agentMessage" when complete && (itemId is null || !streamed.Contains(itemId)):
                return new(ProviderStreamEventKind.TextDelta, item.Text("text") ?? "", StartsMessage: true);
            case "contextCompaction" when itemId is { Length: > 0 and <= 256 } &&
                    !string.IsNullOrWhiteSpace(itemId) && !itemId.Any(char.IsControl):
                return new ProviderStreamEvent(kind, "context_compaction", "context_compaction",
                    ActivityId: "codex-compaction:" + itemId, Activity: ActivityKind.Tool,
                    ToolFailed: complete && item.Text("status") == "failed")
                {
                    ToolDisplayName = "压缩上下文"
                };
            case "commandExecution":
                var exit = item.Field("exitCode");
                var exitCode = exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out var code) ? code : (int?)null;
                var output = item.Text("aggregatedOutput");
                return new(kind, item.Text("command") ?? "", "shell", TimelineToolOutput.RetainCommandTail(output), ActivityId: itemId,
                    Activity: ActivityKind.Command, ToolFailed: complete && (item.Text("status") is "failed" or "declined" ||
                        TimelineToolOutput.CommandIndicatesFailure(exitCode, output)));
            case "fileChange" when item.Field("changes") is { ValueKind: JsonValueKind.Array } changes:
                var paths = changes.EnumerateArray().Select(change => change.Text("path")).OfType<string>().ToArray();
                var recorded = complete && item.Text("status") == "completed" && itemId is { Length: > 0 and <= 512 } &&
                    !string.IsNullOrWhiteSpace(itemId) && !itemId.Any(char.IsControl)
                    ? RecordedCodexFile(changes, paths) : null;
                return new(kind, string.Join('\n', paths), "file_change", ActivityId: itemId, Activity: ActivityKind.FileEdit,
                    ChangedFiles: paths, NativeFileChange: recorded);
            case "mcpToolCall":
                var tool = item.Text("tool") ?? "mcpToolCall";
                var isLiberCode = item.Text("server") == "libercode";
                var result = complete && isLiberCode &&
                    tool is "t3_thread_send" or "t3_thread_wait" or "t3_thread_read"
                    ? TimelineToolOutput.CompactThreadResult(item.Field("result")) : default;
                return new ProviderStreamEvent(kind, tool, tool, result.Preview, ActivityId: itemId, ToolFailed: complete &&
                    (item.Text("status") == "failed" || item.Field("error").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
                     result.Failed))
                {
                    ToolDisplayName = isLiberCode ? NativeMcpToolDisplayName(tool) : null,
                };
            case "webSearch":
                var searchName = item.Text("tool") ?? "webSearch";
                return new(kind, searchName, searchName, ActivityId: itemId);
            default: return null;
        }
    }

    // Labels for the native orchestrator catalog, not aliases or permission checks.
    private static string? NativeMcpToolDisplayName(string tool) => tool switch
    {
        "orchestrator_capabilities" => "Get orchestration capabilities",
        "delegate_task" => "Delegate a child task",
        "task_status" => "Get delegated task status",
        "task_cancel" => "Cancel a delegated task",
        "lc_thread_list" or "t3_thread_list" => "List conversations",
        "lc_thread_read" or "t3_thread_read" => "Read a conversation",
        "t3_thread_send" => "Send to a conversation",
        "t3_thread_wait" => "Wait for a conversation",
        _ => null,
    };
}
