using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using ActivityKind = LiberCode.Contracts.ActivityKind;

namespace LiberCode.Providers;

public enum ProviderStreamEventKind
{
    TextDelta,
    ReasoningDelta,
    ToolCallStarted,
    ToolCallCompleted,
    SessionIdentity,
    Subagent,
    ApprovalRequired,
    ApprovalResolved,
    PermissionNotice,
    Completed,
    Error,
    // Presentation only. Text is a stable phase token, never provider output.
    StartupPhase,
    UserQuestionRequired,
    UserQuestionResolved,
    UserQuestionUnavailable,
    PlanUpdated,
    GeneratedImage,
    ProviderRetryUpdated,
    NativeFollowUpReplyBoundary,
    MuseSessionRecovered,
    PromptAccepted,
    CodexAsyncQuestion,
    OwnedAssistantMessageCompleted
}

public sealed record ClaudeTitleSyncIntent(string TitleAtSend, string? PreviousTitle, string? ExpectedNativeSession,
    Func<bool> StillOwns);

public enum AcpToolCallStatus { Pending, InProgress, Completed, Failed, Cancelled }

public sealed record ProviderStreamEvent(
    ProviderStreamEventKind Kind,
    string Text,
    string? ToolName = null,
    string? Detail = null,
    ProviderSubagentUpdate? Subagent = null,
    string? ActivityId = null,
    ActivityKind? Activity = null,
    bool StartsMessage = false,
    IReadOnlyList<string>? ChangedFiles = null,
    ProviderApproval? Approval = null,
    string? MessageId = null,
    bool ReplacesMessage = false, bool ToolFailed = false, ProviderUserQuestion? UserQuestion = null,
    ProviderTurnPlan? Plan = null, ProviderGeneratedImage? Image = null, ProviderUsageLimit? UsageLimit = null,
    ProviderRetryProgress? ProviderRetry = null, CodexTurnUsage? CodexUsage = null, string? NativeTurnId = null, ProviderNativeFileChange? NativeFileChange = null, ClaudeTurnUsage? ClaudeUsage = null,
    string? PromptReceiptId = null)
{
    public string? ToolDisplayName { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public AcpToolCallStatus? AcpToolStatus { get; internal init; }
    public int? CommandExitCode { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ToolSearchDisplay? SearchDisplay { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int? CodexViewedImageIndex { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOwnedCodexRecordedEdit { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OwnedAssistantItemId { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOwnedAssistantContinuationWork { get; internal init; }
    // Ephemeral exact owned raw empty-command start receipt, never persisted or inferred from a label.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOwnedCodexExplicitEmptyCommandStart { get; internal init; }
    public ProviderResumeRefusal? ResumeRefusal { get; init; }
    public bool ExplicitCodexStopConfirmed { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOwnedExplicitCodexCompaction { get; internal init; }
    public ClaudeContextSnapshot? ClaudeContext { get; init; }
    public ClaudeCompactionReceipt? ClaudeCompaction { get; init; }
    // Ephemeral receipt time, from the existing accepted compact_boundary
    // frame. Kept separately so the raw receipt/wire contract is unchanged.
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? ClaudeCompactionObservedAt { get; init; }
    public ClaudeNativeTitleSyncReceipt? ClaudeTitleSync { get; init; }
    public CodexMcpStartupNotice? CodexMcpStartup { get; init; }
    public CodexAsyncQuestion? CodexAsyncQuestion { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CodexWatchReply? CodexWatchReply { get; internal init; }
}

public sealed record CodexMcpStartupNotice(string Server, bool RequiresSignIn);

public enum ProviderNativeFileOperation { Edit, Add, Delete, Update }

public sealed record ProviderNativeFileChange(string File, string? OldText, string? NewText, string? Patch)
{
    // A one-sided edit (e.g. Muse "write") is not evidence of creation or deletion.
    public ProviderNativeFileOperation Operation { get; init; }
    public string? MovePath { get; init; }
}

public sealed class ProviderGeneratedImage(string codexHome, string threadId, string? savedPath, string? inlineBase64 = null)
{
    public string CodexHome { get; } = codexHome;
    public string ThreadId { get; } = threadId;
    public string? SavedPath { get; } = savedPath;
    // Do not format generated payloads into record debug strings.
    public string? InlineBase64 { get; } = inlineBase64;
}

public sealed record ProviderTurnRequest(
    string WorkingDirectory,
    string Prompt,
    ModelSelection Selection,
    RuntimeMode RuntimeMode,
    InteractionMode InteractionMode,
    ProviderLaunch? Launch = null,
    ProviderConfiguration? Configuration = null,
    string? SessionDirectory = null,
    IReadOnlyList<MessageAttachment>? Attachments = null,
    string? Command = null,
    string? CommandArguments = null,
    string? TrailingCommandText = null,
    string? ResumeSessionId = null,
    ProviderOrchestrator? Orchestrator = null,
    bool IsDelegated = false,
    IReadOnlyList<string>? AdditionalWorkingDirectories = null,
    string? ConversationOwnerId = null,
    string? CodexThreadReuseScope = null,
    Guid? NativeSteerRunId = null,
    Action<ProviderNativeSteerRegistration?>? RegisterNativeSteer = null, bool RequireExactResume = false,
    LiberCode.Core.Mcp.OrchestratorMcpServer? CodexOrchestrator = null, string? PiSessionScope = null,
    MuseMissingSessionRecovery? MuseRecovery = null)
{
    public CodexGoalCommand? CodexGoal { get; init; }
    public bool ImportedNativeSession { get; init; }
    public CancellationToken ExplicitCodexStop { get; init; }
    public Action<bool>? SetCodexQueuedStopAvailable { get; init; }
    public bool ExpandPiSkillReferences { get; init; }
    public bool ClaudeSkillAttachmentContext { get; init; }
    public bool ExplicitClaudeCompaction { get; init; }
    public Func<bool>? ConfirmExplicitClaudeCompaction { get; init; }
    public CodexManualResumeAnchor? ManualCodexResume { get; init; }
    public Func<bool>? ConfirmManualCodexResume { get; init; }
    public CodexStartupBoundary? StartupBoundary { get; init; }
    public ClaudeTitleSyncIntent? ClaudeTitleSync { get; init; }
    public bool ExplicitAcpCompaction { get; init; }
    public Func<bool>? ConfirmExplicitAcpCompaction { get; init; }
    public Func<bool>? ConfirmManualAcpBusyRetry { get; init; }
}

public sealed record ProviderNativeSteerRegistration(NativeSteerTurnIdentity Identity, NativeSteerLease Lease,
    string? PiCompactScope = null)
{
    public Func<string, bool>? ClaudeNeedsOwnTurn { get; init; }
    public Func<string?>? TakeClaudeUnreadGuideOnExplicitStop { get; init; }
}

public interface IStreamingProviderDriver : IProviderDriver
{
    IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        CancellationToken cancellationToken = default);
}

internal static class ProviderProcess
{
    internal static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

public sealed class ClaudeCliDriver : IStreamingProviderDriver, IDisposable
{
    private readonly TimeSpan _startupTimeout;
    private readonly ClaudeLiveQuerySlot _liveQueries;

    public ClaudeCliDriver() : this(TimeSpan.FromSeconds(30)) { }

    internal ClaudeCliDriver(TimeSpan startupTimeout, TimeSpan? liveLeaseTimeout = null)
    {
        _startupTimeout = startupTimeout;
        _liveQueries = new(liveLeaseTimeout ?? TimeSpan.FromSeconds(20));
    }

    public void Dispose() => _liveQueries.Dispose();

    public ProviderDriverKind Kind => ProviderDriverKind.Claude;
    public string DisplayName => "Claude";

    internal static bool IsSupportedEffort(string effort) => effort is "low" or "medium" or "high" or "xhigh" or "max";

    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BuiltInProviderCatalog.GetDefaultInstances().First(p => p.Driver == Kind));

    internal const string DynamicMcpEnvironment = "LIBERCODE_CLAUDE_DYNAMIC_MCP";
    internal const string DynamicMcpArgument = "--libercode-dynamic-mcp";
    internal const string LiveQueryArgument = "--libercode-live-query";
    private const string ClaudeOwnershipLost = "Claude Code 返回了不属于当前会话或轮次的事件，已关闭连接。";
    private const string UnconfirmedResume = "无法确认 Claude Code 恢复了同一个会话，未发送继续消息。";

    public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var launch = request.Launch;
        var liveOptIn = launch?.Arguments.Contains(LiveQueryArgument, StringComparer.Ordinal) == true;
        var argumentOptIn = liveOptIn || launch?.Arguments.Contains(DynamicMcpArgument, StringComparer.Ordinal) == true;
        if (argumentOptIn && launch is not null)
            request = request with { Launch = launch with
            {
                Arguments = launch.Arguments.Where(arg => arg is not (DynamicMcpArgument or LiveQueryArgument)).ToArray()
            } };
        var environmentOptIn = launch?.Environment.TryGetValue(DynamicMcpEnvironment, out var configured) == true
            ? configured == "1"
            : launch?.RemovedEnvironment.Contains(DynamicMcpEnvironment, StringComparer.Ordinal) != true &&
                Environment.GetEnvironmentVariable(DynamicMcpEnvironment) == "1";
        // A persistent/configured CLI MCP registration set is not ours to replace.
        var mode = request.Launch?.Remote is null && request.Orchestrator is not null &&
            request.Launch?.Arguments.Any(arg => arg.Split('=', 2)[0] == "--mcp-config") != true &&
            (argumentOptIn || environmentOptIn)
            ? new DynamicMcpAttempt(liveOptIn) : null;
        var ticket = _liveQueries.NewTurn(request.ConversationOwnerId);
        if (ticket.Blocked)
        {
            yield return new(ProviderStreamEventKind.Error, "此 Claude 会话仍有一轮在执行，未发送新消息。");
            yield break;
        }
        try
        {
            await foreach (var evt in ExecuteClaudeTurnAsync(request, mode, ticket, cancellationToken))
                yield return evt;
            if (mode?.FallbackBeforePrompt == true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new(ProviderStreamEventKind.PermissionNotice,
                    "Claude Code 不支持为此轮动态连接 LiberCode 工具，正在改用标准连接方式。");
                await foreach (var evt in ExecuteClaudeTurnAsync(request, null, ticket, cancellationToken))
                    yield return evt;
            }
        }
        finally { _liveQueries.EndTurn(ticket); }
    }

    private sealed class DynamicMcpAttempt(bool live)
    {
        public bool Live { get; } = live;
        public bool FallbackBeforePrompt { get; set; }
    }

    private async IAsyncEnumerable<ProviderStreamEvent> ExecuteClaudeTurnAsync(
        ProviderTurnRequest request, DynamicMcpAttempt? dynamicMcp, ClaudeLiveQuerySlot.Ticket ticket,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (request.Launch?.Arguments.Any(IsPermissionOverride) == true)
        {
            yield return new(ProviderStreamEventKind.Error, "Claude 自定义参数与会话权限或审批通道冲突。");
            yield break;
        }
        var thinking = request.Selection.Thinking;
        if (thinking is not null && request.Launch?.Arguments.Any(arg => arg.Split('=', 2)[0] == "--settings") == true)
        {
            yield return new(ProviderStreamEventKind.Error, "Claude 自定义 --settings 与模型选择器的 Thinking 设置冲突。请在其中一处配置此选项。");
            yield break;
        }
        var psi = new ProcessStartInfo(request.Launch?.Executable ?? "claude")
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (request.Launch?.Remote is null)
            ProviderSetup.RemoveClaudeHostSessionEnvironment(psi);
        request.Launch?.Apply(psi);
        if (request.Launch?.Remote is null) psi.Environment.Remove(DynamicMcpEnvironment);
        psi.ArgumentList.Add("-p");
        if (dynamicMcp is null && request.Orchestrator is { } interfaceLaunch)
        {
            psi.ArgumentList.Add("--mcp-config");
            psi.ArgumentList.Add("{\"mcpServers\":{\"libercode\":" + interfaceLaunch.AsStdioJson() + "}}");
        }
        foreach (var directory in request.AdditionalWorkingDirectories ?? [])
        {
            psi.ArgumentList.Add("--add-dir");
            psi.ArgumentList.Add(directory);
        }
        psi.ArgumentList.Add("--permission-mode");
        psi.ArgumentList.Add(PermissionMode(request));
        if (request.InteractionMode == InteractionMode.Plan)
        {
            psi.ArgumentList.Add("--disallowedTools");
            psi.ArgumentList.Add("ExitPlanMode");
        }
        psi.ArgumentList.Add("--permission-prompt-tool=stdio");
        psi.ArgumentList.Add("--input-format");
        psi.ArgumentList.Add("stream-json");
        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("stream-json");
        psi.ArgumentList.Add("--verbose");
        psi.ArgumentList.Add("--include-partial-messages");
        var enableQuerySteer = request.Launch?.Remote is null && !request.IsDelegated &&
            request.NativeSteerRunId is { } steerRun && steerRun != Guid.Empty && request.RegisterNativeSteer is not null;
        if (enableQuerySteer) psi.ArgumentList.Add("--replay-user-messages");
        var effort = ProviderSetup.ClaudeWireEffort(request.Selection.Effort.ToLowerInvariant(), request.Selection.ModelId);
        if (effort is not null && IsSupportedEffort(effort))
        {
            psi.ArgumentList.Add("--effort");
            psi.ArgumentList.Add(effort);
        }
        // Thinking is an initialization setting; the SDK only guarantees
        // applying selected other settings to a running session.
        if (thinking is { } enabled)
        {
            psi.ArgumentList.Add("--settings");
            psi.ArgumentList.Add(enabled ? "{\"alwaysThinkingEnabled\":true}" : "{\"alwaysThinkingEnabled\":false}");
        }
        var wireModel = ProviderSetup.ClaudeWireModel(request.Selection);
        if (!string.IsNullOrWhiteSpace(wireModel))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(wireModel);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var live = dynamicMcp?.Live == true && !request.IsDelegated &&
            !string.IsNullOrWhiteSpace(request.ConversationOwnerId) && request.Launch is { Arguments.Count: 0 } &&
            Path.IsPathFullyQualified(psi.FileName) && request.Launch.Environment.TryGetValue("ANTHROPIC_API_KEY", out var apiKey) &&
            !string.IsNullOrWhiteSpace(apiKey) &&
            (!psi.Environment.TryGetValue("ANTHROPIC_AUTH_TOKEN", out var authToken) || string.IsNullOrWhiteSpace(authToken));
        string? liveScope = null;
        if (live)
        {
            psi.Environment["CLAUDE_CODE_SDK_READS_SESSION_STATE"] = "1";
            liveScope = ClaudeLiveQuery.TryScope(psi, request);
            if (liveScope is null)
            {
                live = false;
                psi.Environment.Remove("CLAUDE_CODE_SDK_READS_SESSION_STATE");
            }
        }
        var resumeId = ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId) ? request.ResumeSessionId : null;
        if (request.ExplicitClaudeCompaction &&
            (request.Launch?.Remote is not null || request.IsDelegated || !request.RequireExactResume ||
             resumeId is null || request.ConversationOwnerId is not { Length: > 0 } ||
             request.Command is not (null or "compact") || request.Prompt != "/compact" ||
             !string.IsNullOrEmpty(request.CommandArguments) || request.TrailingCommandText is not null ||
             request.Attachments is { Count: > 0 } || request.NativeSteerRunId is not null ||
             request.AdditionalWorkingDirectories is { Count: > 0 }))
        {
            yield return new(ProviderStreamEventKind.Error, "无法确认原 Claude 会话或压缩请求已变更，未发送压缩命令。");
            yield break;
        }
        if ((request.RequireExactResume || request.ImportedNativeSession) && resumeId is null)
        {
            yield return new(ProviderStreamEventKind.Error, UnconfirmedResume);
            yield break;
        }
        if (!await _liveQueries.TryClaimSessionAsync(ticket, resumeId))
        {
            yield return new(ProviderStreamEventKind.Error, ClaudeOwnershipLost);
            yield break;
        }
        var query = await _liveQueries.TakeAsync(ticket, liveScope, resumeId);
        var warm = query is not null;
        if (!warm && request.Launch?.Remote is null && resumeId is not null &&
            await ClaudeResumeTranscript.CheckAsync(psi, resumeId, request.ImportedNativeSession, cancellationToken) is { } refusal)
        {
            // Do not send a new message under an empty imported identity or
            // replace it automatically. The composer can offer a fresh context.
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error,
                refusal == ProviderResumeRefusal.EmptyClaudeTranscript
                    ? "原 Claude 会话只有元数据，没有可恢复的消息。未发送消息；如需继续，请明确开启新上下文。"
                    : "无法确认导入的原 Claude 会话有可恢复的历史。未发送消息；如需继续，请明确开启新上下文。")
            {
                ResumeRefusal = refusal
            };
            yield break;
        }
        if (resumeId is not null)
        {
            psi.ArgumentList.Add("--resume");
            psi.ArgumentList.Add(resumeId);
        }
        if (!warm)
        {
            var started = Process.Start(ProviderSetup.WrapRemote(psi, request.Launch));
            if (started is null)
            {
                yield return new(ProviderStreamEventKind.Error, "Unable to launch `claude` CLI.");
                yield break;
            }
            query = new ClaudeLiveQuery(started, live, live ? _liveQueries.Forget : null);
            if (live) _liveQueries.Track(query);
        }
        var owner = query!;
        var proc = owner.Process;
        var output = owner.Output;
        using var input = new ClaudeTurnInput(proc, cancellationToken);
        using var authority = owner.BeginTurn(input, cancellationToken, warm, resumeId);
        if (authority is null)
        {
            await owner.DisposeAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (dynamicMcp is not null) dynamicMcp.FallbackBeforePrompt = true;
            yield break;
        }
        using var stop = cancellationToken.Register(input.RequestCancellation);
        string? keepSessionId = null;
        var steer = enableQuerySteer ? new ClaudeNativeSteer() : null;
        var steerSkillScope = enableQuerySteer && request.Launch is { Remote: null, Arguments.Count: 0 } &&
            (request.AdditionalWorkingDirectories?.Count ?? 0) == 0
            ? ClaudeSteerSkills.TryCreateScope(psi)
            : null;
        authority.Steer = steer;
        var steerRegistered = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (warm)
                yield return new(ProviderStreamEventKind.StartupPhase, "ready");
            else if (request.Launch?.Remote is not null)
                yield return new(ProviderStreamEventKind.StartupPhase, "connecting");
            else
                yield return new(ProviderStreamEventKind.StartupPhase, resumeId is not null ? "resume" : "starting");
            var requestedFast = request.Selection.ServiceTier == "fast";
            (bool FastBlocked, string? Error, string? SessionId) startup = warm
                ? (false, null, resumeId)
                : await InitializeClaudeTurnAsync(input, output, request.Selection, resumeId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (startup.Error is not null)
                ProviderProcess.Stop(proc);
            var fastNoticeShown = startup.FastBlocked;
            if (fastNoticeShown)
                yield return new(ProviderStreamEventKind.PermissionNotice, "Claude 报告快速模式当前不可用，此轮可能以标准速度运行。");
            if (startup.Error is { } startupError)
            {
                yield return new(ProviderStreamEventKind.Error, startupError);
                yield break;
            }
            var sessionId = startup.SessionId;
            if (resumeId is not null && sessionId is not null && sessionId != resumeId)
            {
                yield return new(ProviderStreamEventKind.Error, UnconfirmedResume);
                yield break;
            }
            if (dynamicMcp is not null)
            {
                var (attached, bridgeSession) = await SetClaudeTurnMcpAsync(input, owner, request.Orchestrator, live, cancellationToken);
                if (!attached)
                {
                    // Unsupported bridges can fall back only before sending a
                    // prompt, and not when another native session appeared.
                    if (owner.CanGrant(authority)) dynamicMcp.FallbackBeforePrompt = true;
                    else yield return new(ProviderStreamEventKind.Error, ClaudeOwnershipLost);
                    yield break;
                }
                if (resumeId is not null && bridgeSession is not null && bridgeSession != resumeId)
                {
                    yield return new(ProviderStreamEventKind.Error, UnconfirmedResume);
                    yield break;
                }
                sessionId ??= bridgeSession;
            }
            // The --resume argument is a request, not proof the CLI loaded that session.
            if (request.RequireExactResume && sessionId != resumeId)
            {
                yield return new(ProviderStreamEventKind.Error, UnconfirmedResume);
                yield break;
            }
            if (request.InteractionMode != InteractionMode.Plan && request.RuntimeMode is RuntimeMode.Auto or RuntimeMode.FullAccess)
                yield return new(ProviderStreamEventKind.PermissionNotice, "Claude 使用提供方的默认工具规则，仍会显示提供方要求的审批。");
            if (!owner.ConfirmSession(authority, sessionId) || !await _liveQueries.TryClaimSessionAsync(ticket, sessionId))
            {
                yield return new(ProviderStreamEventKind.Error, ClaudeOwnershipLost);
                yield break;
            }
            var knownTitle = request.ClaudeTitleSync is { } proposedTitle &&
                request.Launch?.Remote is null && !request.IsDelegated && !request.ImportedNativeSession &&
                request.ConversationOwnerId is { Length: > 0 } && !request.ExplicitClaudeCompaction &&
                ValidClaudeTitle(proposedTitle.TitleAtSend) ? proposedTitle : null;
            var titleSyncConfirmed = false;
            if (knownTitle is { PreviousTitle: { } lastTitle } rename && lastTitle != rename.TitleAtSend &&
                sessionId is { } native && resumeId == native && rename.ExpectedNativeSession == native &&
                owner.CanGrant(authority) && rename.StillOwns())
            {
                titleSyncConfirmed = await TrySyncClaudeTitleAsync(input, owner, authority, native, rename, cancellationToken);
                if (!owner.CanGrant(authority))
                {
                    yield return new(ProviderStreamEventKind.Error, ClaudeOwnershipLost);
                    yield break;
                }
            }
            var prompt = await ProviderAttachmentInput.ClaudeMessageAsync(request, cancellationToken, steer?.PromptUuid);
            Func<bool>? maySendCompact = request.ExplicitClaudeCompaction
                ? () => owner.CanDispatch(authority) && request.ConfirmExplicitClaudeCompaction?.Invoke() == true
                : null;
            if (maySendCompact?.Invoke() == false)
            {
                yield return new(ProviderStreamEventKind.Error, "已切换会话，未发送 Claude 压缩命令。");
                yield break;
            }
            if (!owner.BeginPrompt(authority))
            {
                if (dynamicMcp is not null && owner.CanGrant(authority)) dynamicMcp.FallbackBeforePrompt = true;
                else yield return new(ProviderStreamEventKind.Error, ClaudeOwnershipLost);
                yield break;
            }
            if (await WriteClaudeFirstPromptAsync(input, prompt, cancellationToken, maySendCompact) is { } promptError)
            {
                yield return new(ProviderStreamEventKind.Error, promptError);
                yield break;
            }
            if (sessionId is not null)
                yield return new(ProviderStreamEventKind.SessionIdentity, sessionId);
            var streamedText = false;
            var usageLimit = new ClaudeUsageLimit();
            var taskChecklist = new ClaudeTaskChecklist(request.Launch?.Remote is null &&
                request.ConversationOwnerId is { Length: > 0 } taskOwner && resumeId is { } requestedTaskSession
                ? () => sessionId == requestedTaskSession ? ClaudeStoredTaskList.Read(psi, taskOwner, requestedTaskSession) : []
                : null);
            string? heldOriginal = null;
            var startsSteerReply = false;
            var crossedSteer = false;
            var steerUsage = new ClaudeSteerTokenAccounting();
            string? heldUsageId = null;
            var hasSubagents = false;
            ClaudeContextSnapshot? contextSnapshot = null;
            ClaudeCompactionReceipt? compactReceipt = null;
            DateTimeOffset? compactObservedAt = null;
            var competingCompactBoundaries = false;
            while (await ReadClaudeSteerLineAsync(output, steer, cancellationToken) is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!owner.CanDispatch(authority))
                {
                    yield return new(ProviderStreamEventKind.Error, ClaudeOwnershipLost);
                    yield break;
                }
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (steer is not null && steer.TakeFilteredResult(line, out var keepOriginal, out var measuredSegment))
                {
                    if (keepOriginal)
                    {
                        heldOriginal = line;
                        heldUsageId = measuredSegment;
                    }
                    continue;
                }
                if (!steerRegistered && steer?.ProvenSession is { } steerSession && owner.CanGrant(authority))
                {
                    var identity = new NativeSteerTurnIdentity(request.NativeSteerRunId!.Value, steerSession, steer.PromptUuid);
                    var skillNames = steerSkillScope?.Read(cancellationToken);
                    request.RegisterNativeSteer!(new(identity, new NativeSteerLease(identity,
                        new ComposerRunningTurn(request.Selection, request.RuntimeMode, request.InteractionMode),
                        true, (steerRequest, ct) =>
                        {
                            if (ClaudeSteerSkills.Mentions(steerRequest.Text).Any() &&
                                (steerSkillScope?.Read(ct) is not { } current ||
                                 ClaudeSteerSkills.Mentions(steerRequest.Text).Any(current.Contains)))
                                return ValueTask.FromResult(new NativeSteerReceipt(null, Rejected: true));
                            return steer.SendAsync(steerRequest, input, authority.Disconnected, ct,
                                () => owner.CanGrant(authority));
                        },
                        retainCorrelatedReceiptOnTerminal: true, allowsClaudeModelSteer: true))
                    {
                        TakeClaudeUnreadGuideOnExplicitStop = request.Launch?.Remote is null
                            ? () => owner.CanGrant(authority) ? steer.TakeUnreadGuideOnExplicitStop() : null
                            : null,
                        ClaudeNeedsOwnTurn = skillNames is null
                            ? null : text => ClaudeSteerSkills.Mentions(text).Any(skillNames.Contains)
                    });
                    steerRegistered = true;
                }
                if (steer?.TakeAcceptance(line) == true)
                {
                    // Unlike a new local queue entry, this is another reply
                    // segment in the same app run. Do not suppress its full
                    // assistant frame because the original reply had deltas.
                    streamedText = false;
                    startsSteerReply = crossedSteer = true;
                }
                if (heldOriginal is not null && steer?.TakeCrossedNotice() == true)
                {
                    var prior = heldUsageId is null ? null : ClaudeTokenAccounting.Report(
                        ProviderWire.Parse(heldOriginal), hasSubagents, completed: false, crossedSteer: false);
                    steerUsage.Observe(heldUsageId, prior);
                    yield return new(ProviderStreamEventKind.PermissionNotice, "Claude 已在同一会话的下一段接收引导。",
                        ClaudeUsage: steerUsage.Partial(hasSubagents));
                }
                var frame = ProviderWire.Parse(line);
                var isChildFrame = ProviderOrchestrationEvents.IsClaudeChildFrame(line);
                var completed = !isChildFrame && frame.Text("type") == "result";
                var frameSession = frame.Text("session_id");
                if (request.ExplicitClaudeCompaction && !isChildFrame && sessionId == resumeId &&
                    frameSession == resumeId && frame.Text("type") == "system" &&
                    frame.Text("subtype") == "compact_boundary" &&
                    frame.Text("uuid") is { } boundaryId && Guid.TryParse(boundaryId, out var boundary) && boundary != Guid.Empty &&
                    frame.Field("compact_metadata") is { ValueKind: JsonValueKind.Object } metadata &&
                    metadata.Text("trigger") == "manual")
                {
                    var count = metadata.Field("post_tokens");
                    long? post = count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out var raw) &&
                        raw is > 0 and <= 9_007_199_254_740_991L ? raw : null;
                    if (compactReceipt is not null && compactReceipt.NativeBoundaryId != boundaryId)
                        competingCompactBoundaries = true;
                    if (compactReceipt is null)
                    {
                        compactReceipt = new(resumeId!, boundaryId, post);
                        compactObservedAt = DateTimeOffset.UtcNow;
                    }
                }
                var rootSessionMatches = !isChildFrame &&
                    (sessionId is null || frameSession is null || frameSession == sessionId);
                if (rootSessionMatches) usageLimit.Observe(frame);
                if (isChildFrame && sessionId is not null && frameSession == sessionId &&
                    frame.Text("type") is "assistant" or "stream_event" or "result")
                    hasSubagents = true;
                // Snapshot identity before processing a result: a terminal frame cannot
                // grant itself authority by being the first report of a native session.
                var mayReportUsage = completed && sessionId is not null && frameSession == sessionId;
                if (!isChildFrame && request.Launch?.Remote is null && !request.IsDelegated && !crossedSteer &&
                    sessionId is { } contextSession && frameSession == contextSession && frame.Text("type") == "assistant" &&
                    ClaudeTokenAccounting.Context(frame, contextSession, DateTimeOffset.UtcNow) is { } measuredContext)
                    contextSnapshot = measuredContext;
                var limitTerminal = completed && rootSessionMatches ? usageLimit.Terminal(frame, DateTimeOffset.UtcNow) : null;
                var canDrain = true;
                if (completed && dynamicMcp is not null)
                {
                    var (detached, _) = await SetClaudeTurnMcpAsync(input, owner, null, live, cancellationToken);
                    canDrain = detached;
                    if (!detached) ProviderProcess.Stop(proc);
                    if (canDrain && live && limitTerminal is null && sessionId is not null && (resumeId is null || resumeId == sessionId) &&
                        frame.Field("is_error").ValueKind == JsonValueKind.False && !HasClaudeTerminalApiFailure(frame))
                    {
                        try
                        {
                            await authority.IdleAfterTerminal.Task.WaitAsync(TimeSpan.FromMilliseconds(400), cancellationToken);
                            if (steer?.MutableSettingsTouched != true) keepSessionId = sessionId;
                        }
                        catch (TimeoutException) { }
                    }
                }
                if (!owner.CanDispatch(authority))
                {
                    yield return new(ProviderStreamEventKind.Error, ClaudeOwnershipLost);
                    yield break;
                }
                if (!fastNoticeShown && requestedFast && completed && ProviderSetup.HasClaudeBlockedFastMode(frame))
                {
                    fastNoticeShown = true;
                    yield return new(ProviderStreamEventKind.PermissionNotice, "Claude 报告快速模式当前不可用，此轮可能以标准速度运行。");
                }
                if (frame.Text("type") == "control_request" && frame.Text("request_id") is { Length: > 0 } id)
                {
                    var body = frame.Field("request");
                    var tool = body.Text("tool_name");
                    var toolInput = body.Field("input");
                    if (body.Text("subtype") != "can_use_tool" || string.IsNullOrWhiteSpace(tool) || toolInput.ValueKind != JsonValueKind.Object)
                    {
                        await SendClaudeControlAsync(input, authority,
                            ControlReply(id, "error", "\"error\":\"Unsupported control request\""), cancellationToken);
                        continue;
                    }
                    var approval = authority.Approvals.Begin(id, tool, DescribeAction(body, toolInput));
                    if (approval is null) continue;
                    if (steer?.WaitingForContinuation == true)
                    {
                        approval.TryDecide(ProviderApprovalDecision.Deny);
                    }
                    else if (request.InteractionMode == InteractionMode.Plan) approval.Cancel();
                    else yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                    var decision = await approval.WaitAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (owner.CanGrant(authority) && authority.Approvals.CanReply(id))
                        await SendClaudeControlAsync(input, authority, BuildApprovalReply(id, toolInput, decision),
                            cancellationToken, () => owner.CanGrant(authority) && authority.Approvals.CanReply(id));
                    steer?.ApprovalResolved(id);
                    yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);
                    continue;
                }
                foreach (var orchestration in ProviderOrchestrationEvents.ParseClaude(line))
                {
                    if (orchestration.Kind == ProviderStreamEventKind.SessionIdentity)
                    {
                        if (isChildFrame || orchestration.Text == sessionId) continue;
                        if (live && !await _liveQueries.TryClaimSessionAsync(ticket, orchestration.Text))
                        {
                            owner.Stop();
                            yield return new(ProviderStreamEventKind.Error, ClaudeOwnershipLost);
                            yield break;
                        }
                        sessionId = orchestration.Text;
                    }
                    yield return orchestration;
                }
                if (sessionId is not null && frameSession == sessionId && taskChecklist.Observe(frame) is { } taskPlan)
                    yield return new(ProviderStreamEventKind.PlanUpdated, "", Plan: taskPlan);
                if (isChildFrame) continue;
                var partialText = false;
                var evt = limitTerminal ?? ParseClaudeNdjsonLine(line, streamedText, out partialText);
                streamedText |= partialText;
                if (evt is { Kind: ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error })
                {
                    var finalUsage = mayReportUsage ? ClaudeTokenAccounting.Report(frame, hasSubagents,
                        evt.Kind == ProviderStreamEventKind.Completed, crossedSteer: false) : null;
                    evt = evt with { ClaudeUsage = crossedSteer
                        ? steerUsage.Finish(finalUsage, steer?.IsExactAcceptedUsageResult(frame) == true, hasSubagents)
                        : finalUsage };
                    if (mayReportUsage && !crossedSteer && evt.Kind == ProviderStreamEventKind.Completed &&
                        frame.Text("subtype") == "success" && contextSnapshot?.NativeSessionId == sessionId)
                        evt = evt with { ClaudeContext = contextSnapshot };
                    if (knownTitle is { } sync && mayReportUsage && !crossedSteer &&
                        evt.Kind == ProviderStreamEventKind.Completed && sessionId is { } syncedSession &&
                        frame.Text("subtype") == "success" && frame.Field("is_error").ValueKind == JsonValueKind.False &&
                        (sync.ExpectedNativeSession is null || sync.ExpectedNativeSession == syncedSession))
                    {
                        var baseline = sync.PreviousTitle is null || titleSyncConfirmed ? sync.TitleAtSend : sync.PreviousTitle;
                        evt = evt with { ClaudeTitleSync = new(syncedSession, baseline) };
                    }
                    if (request.ExplicitClaudeCompaction && evt.Kind == ProviderStreamEventKind.Completed &&
                        mayReportUsage && frameSession == resumeId && sessionId == resumeId &&
                        frame.Text("subtype") == "success" && frame.Field("is_error").ValueKind == JsonValueKind.False &&
                        !competingCompactBoundaries && compactReceipt is not null &&
                        owner.CanDispatch(authority) && !cancellationToken.IsCancellationRequested)
                        evt = evt with { ClaudeCompaction = compactReceipt, ClaudeCompactionObservedAt = compactObservedAt };
                }
                if (frame.Text("type") == "result" && frame.Field("permission_denials") is { ValueKind: JsonValueKind.Array } denials)
                {
                    var tools = denials.EnumerateArray().Select(denial => denial.Text("tool_name")).OfType<string>().Distinct().ToArray();
                    if (tools.Length > 0)
                        yield return new(ProviderStreamEventKind.PermissionNotice, "Claude 报告以下工具调用已被拒绝：" + string.Join(", ", tools));
                }
                if (evt is { Kind: ProviderStreamEventKind.TextDelta } && startsSteerReply)
                {
                    startsSteerReply = false;
                    evt = evt with { StartsMessage = true };
                }
                else if (evt is { Kind: ProviderStreamEventKind.Completed, Text.Length: > 0 } && startsSteerReply)
                {
                    startsSteerReply = false;
                    yield return new(ProviderStreamEventKind.TextDelta, evt.Text, StartsMessage: true);
                }
                if (evt is not null)
                    yield return evt;
                if (completed)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // If revocation was ambiguous, the transport has already been killed.
                    if (!canDrain || keepSessionId is not null) yield break;
                    try { await input.CloseAsync(cancellationToken); }
                    catch (IOException) { cancellationToken.ThrowIfCancellationRequested(); }
                    await WaitForClaudeExitAsync(proc, cancellationToken);
                    yield break;
                }
            }

            if (heldOriginal is not null && steer?.HasAcceptedContinuation != true)
            {
                // An unconsumed steer does not replace the prior result or get
                // resubmitted. The composer receives no positive ACK.
                steer?.Retire();
                owner.Stop();
                if (ParseClaudeNdjsonLine(heldOriginal, streamedText, out _) is { } original)
                {
                    var finalUsage = heldUsageId is null ? null : ClaudeTokenAccounting.Report(
                        ProviderWire.Parse(heldOriginal), hasSubagents, original.Kind == ProviderStreamEventKind.Completed,
                        crossedSteer: false);
                    yield return original with { ClaudeUsage = crossedSteer
                        ? steerUsage.Finish(finalUsage, heldUsageId is not null, hasSubagents) : finalUsage };
                }
                yield break;
            }

            if (await WaitForClaudeExitAsync(proc, cancellationToken))
                yield return new(ProviderStreamEventKind.Error, $"Claude 在返回结果前退出（{proc.ExitCode}）。",
                    ClaudeUsage: steerUsage.Partial(hasSubagents));
            else
            {
                ProviderProcess.Stop(proc);
                yield return new(ProviderStreamEventKind.Error, "Claude 在返回结果前关闭了连接。",
                    ClaudeUsage: steerUsage.Partial(hasSubagents));
            }
        }
        finally
        {
            steer?.Retire();
            if (steerRegistered) request.RegisterNativeSteer!(null);
            // Drain the per-turn cancellation callback before transferring ownership.
            await stop.DisposeAsync();
            if (keepSessionId is not null && liveScope is not null && steer?.MutableSettingsTouched != true &&
                !cancellationToken.IsCancellationRequested && owner.TryPark(authority))
                await _liveQueries.StoreAsync(ticket, liveScope, keepSessionId, owner);
            else
            {
                await input.FinishAsync();
                await owner.DisposeAsync();
            }
        }
    }

    private static bool ValidClaudeTitle(string title) => title is { Length: > 0 and <= 240 } &&
        !string.IsNullOrWhiteSpace(title) && !title.Any(char.IsControl);

    private static async Task<bool> TrySyncClaudeTitleAsync(ClaudeTurnInput input,
        ClaudeLiveQuery owner, ClaudeLiveQuery.Turn authority, string session, ClaudeTitleSyncIntent intent, CancellationToken ct)
    {
        var requestId = "libercode-title-" + Guid.NewGuid().ToString("N");
        owner.ExpectTitleSync(authority, requestId);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        var wrote = false;
        try
        {
            await input.SendAsync("{\"type\":\"control_request\",\"request_id\":" + ProviderWire.Quote(requestId) +
                ",\"request\":{\"subtype\":\"rename_session\",\"title\":" + ProviderWire.Quote(intent.TitleAtSend) +
                ",\"source\":\"host\"}}", budget.Token, mayWrite: () =>
                {
                    wrote = owner.CanGrant(authority) && intent.StillOwns();
                    return wrote;
                });
            if (!wrote) return false;
            while (await owner.Output.ReadAsync(budget.Token) is { } line)
            {
                var frame = ProviderWire.Parse(line);
                if (frame.Field("parent_tool_use_id").ValueKind == JsonValueKind.String) continue;
                if (frame.Text("type") == "result") return false;
                if (frame.Text("type") != "control_response") continue;
                var response = frame.Field("response");
                if (response.Text("request_id") != requestId) continue;
                var source = frame.Field("session_id");
                if (source.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
                    (source.ValueKind != JsonValueKind.String || !source.ValueEquals(session))) continue;
                return owner.CanGrant(authority) && response.Text("subtype") == "success";
            }
            return false;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static async Task<(bool Accepted, string? SessionId)> SetClaudeTurnMcpAsync(ClaudeTurnInput input, ClaudeLiveQuery owner,
        ProviderOrchestrator? bridge, bool live, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var token = deadline.Token;
        var requestId = bridge is null ? "libercode-detach-bridge" : "libercode-attach-bridge";
        if (live) requestId += "-" + Guid.NewGuid().ToString("N");
        owner.ExpectMcp(requestId);
        var servers = bridge is null ? "{}" : "{\"libercode\":" + bridge.AsStdioJson() + "}";
        try
        {
            await input.SendAsync("{\"type\":\"control_request\",\"request_id\":" + ProviderWire.Quote(requestId) +
                ",\"request\":{\"subtype\":\"mcp_set_servers\",\"servers\":" + servers + "}}", token);
            var (response, sessionId, ended, _) = await ReadClaudeStartupResponseAsync(owner.Output, requestId, token);
            if (ended || response.Text("subtype") != "success") return (false, null);
            var result = response.Field("response");
            var errors = result.Field("errors");
            var changed = result.Field(bridge is null ? "removed" : "added");
            var unchanged = result.Field(bridge is null ? "added" : "removed");
            if (errors.ValueKind != JsonValueKind.Object || errors.EnumerateObject().Any() ||
                unchanged.ValueKind != JsonValueKind.Array || unchanged.GetArrayLength() != 0 ||
                changed.ValueKind != JsonValueKind.Array || changed.GetArrayLength() != 1 ||
                changed[0].ValueKind != JsonValueKind.String || changed[0].GetString() != "libercode")
                return (false, null);
            return (true, sessionId);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            return (false, null);
        }
        finally { owner.ExpectMcp(null); }
    }

    private static async Task<bool> WaitForClaudeExitAsync(Process proc, CancellationToken ct)
    {
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(ct);
        drain.CancelAfter(TimeSpan.FromSeconds(2));
        try { await proc.WaitForExitAsync(drain.Token); return true; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    private static async Task SendClaudeControlAsync(ClaudeTurnInput input, ClaudeLiveQuery.Turn authority,
        string frame, CancellationToken ct, Func<bool>? mayWrite = null)
    {
        try
        {
            await input.SendAsync(frame, authority.Disconnected,
                mayWrite: () => !input.IsCompleted && (mayWrite?.Invoke() ?? true));
        }
        catch (Exception error) when (authority.Disconnected.IsCancellationRequested &&
            error is OperationCanceledException or IOException)
        {
            ct.ThrowIfCancellationRequested();
        }
    }

    private static async Task<string?> ReadClaudeSteerLineAsync(ProviderLineReader output, ClaudeNativeSteer? steer,
        CancellationToken token)
    {
        if (steer?.HoldRemaining() is not { } remaining) return await output.ReadAsync(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(remaining);
        try { return await output.ReadAsync(deadline.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    private static async Task<string?> WriteClaudeFirstPromptAsync(ClaudeTurnInput input, string prompt, CancellationToken ct,
        Func<bool>? mayWrite = null)
    {
        try
        {
            var authorized = true;
            await input.SendAsync(prompt, ct, beginsTurn: true,
                mayWrite: mayWrite is null ? null : () => authorized = mayWrite());
            ct.ThrowIfCancellationRequested();
            return authorized ? null : "已切换会话，未发送 Claude 压缩命令。";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "向 Claude Code 发送首条消息超时，无法确认是否收到。";
        }
        catch (IOException)
        {
            ct.ThrowIfCancellationRequested();
            return "向 Claude Code 发送首条消息时连接关闭，无法确认是否收到。";
        }
    }

    private async Task<(bool FastBlocked, string? Error, string? SessionId)> InitializeClaudeTurnAsync(
        ClaudeTurnInput input, ProviderLineReader output, ModelSelection selection, string? resumeId, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_startupTimeout);
        var token = deadline.Token;
        var stage = "初始化";
        var fastBlocked = false;
        const string missingResume = "Claude Code 找不到要恢复的会话。未发送消息，也没有新建会话。";
        try
        {
            const string init = "libercode-initialize";
            await input.SendAsync("{\"type\":\"control_request\",\"request_id\":\"" + init +
                "\",\"request\":{\"subtype\":\"initialize\"}}", token);
            var (initialized, sessionId, ended, missing) = await ReadClaudeStartupResponseAsync(output, init, token, resumeId);
            if (ended) return (false, missing ? missingResume : "Claude Code 在初始化完成前结束了会话，未发送消息。", null);
            if (initialized.ValueKind == JsonValueKind.Undefined)
                return (false, "Claude Code 在初始化时关闭了连接，未发送消息。", null);
            if (initialized.Text("subtype") != "success")
                return (false, "Claude Code 拒绝了初始化，未发送消息。", null);
            fastBlocked = selection.ServiceTier == "fast" &&
                ProviderSetup.HasClaudeBlockedFastMode(initialized.Field("response"));

            if (ClaudeModelFlags(selection) is { } flags)
            {
                stage = "应用模型选项";
                const string requestId = "libercode-model-settings";
                await input.SendAsync(
                    "{\"type\":\"control_request\",\"request_id\":\"" + requestId +
                    "\",\"request\":{\"subtype\":\"apply_flag_settings\",\"settings\":" + flags + "}}", token);
                var (applied, appliedSessionId, endedDuringFlags, missingDuringFlags) =
                    await ReadClaudeStartupResponseAsync(output, requestId, token, resumeId);
                if (endedDuringFlags)
                    return (fastBlocked, missingDuringFlags ? missingResume : "Claude Code 在应用模型选项前结束了会话，未发送消息。", null);
                if (applied.ValueKind == JsonValueKind.Undefined)
                    return (fastBlocked, "Claude Code 在应用模型选项时关闭了连接，未发送消息。", null);
                if (applied.Text("subtype") != "success")
                    return (fastBlocked, "Claude Code 未接受选定的模型选项，未发送消息。", null);
                sessionId ??= appliedSessionId;
            }
            return (fastBlocked, null, sessionId);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Includes both the overall startup deadline and the per-write send deadline.
            return (fastBlocked, $"Claude Code {stage}超时，未发送消息。", null);
        }
        catch (IOException)
        {
            ct.ThrowIfCancellationRequested();
            // Vendor stderr and protocol error text can contain paths or credentials.
            return (fastBlocked, $"Claude Code 在{stage}时关闭了连接，未发送消息。", null);
        }
    }

    private static async Task<(JsonElement Response, string? SessionId, bool Ended, bool ResumeMissing)> ReadClaudeStartupResponseAsync(
        ProviderLineReader output, string requestId, CancellationToken ct, string? resumeId = null)
    {
        string? sessionId = null;
        while (await output.ReadAsync(ct) is { } line)
        {
            var frame = ProviderWire.Parse(line);
            if (frame.Field("parent_tool_use_id").ValueKind == JsonValueKind.String) continue;
            if (frame.Text("type") == "result")
                return (default, null, true, HasExactMissingClaudeResume(frame, resumeId));
            // The SDK's message reader runs during initialize; remember only a validated
            // parent identity here, not arbitrary startup frames, payloads or approvals.
            if (frame.Text("type") == "system" && frame.Text("subtype") == "init" &&
                frame.Text("session_id") is { } id && ProviderOrchestrationEvents.IsSessionId(id))
                sessionId ??= id;
            if (frame.Text("type") != "control_response") continue;
            var response = frame.Field("response");
            if (response.Text("request_id") == requestId && response.Text("subtype") is "success" or "error")
                return (response, sessionId, false, false);
        }
        return default;
    }

    private static bool HasExactMissingClaudeResume(JsonElement result, string? resumeId)
    {
        if (resumeId is null || result.Field("is_error").ValueKind != JsonValueKind.True ||
            result.Field("errors") is not { ValueKind: JsonValueKind.Array } errors)
            return false;
        var session = result.Field("session_id");
        if (session.ValueKind != JsonValueKind.Undefined &&
            (session.ValueKind != JsonValueKind.String || !session.ValueEquals(resumeId)))
            return false;

        // Match the provider's explicit diagnosis for this request only. No
        // provider output or native session identifier reaches the UI message.
        var expected = "No conversation found with session ID: " + resumeId;
        return errors.EnumerateArray().Take(16).Any(error => error.ValueKind == JsonValueKind.String && error.ValueEquals(expected));
    }

    internal static string? ClaudeModelFlags(ModelSelection selection)
    {
        var values = new List<string>();
        if (selection.ServiceTier is "fast" or "standard") values.Add(selection.ServiceTier == "fast" ? "\"fastMode\":true" : "\"fastMode\":false");
        if (selection.Ultracode is { } ultracode) values.Add(ultracode ? "\"ultracode\":true" : "\"ultracode\":false");
        return values.Count == 0 ? null : "{" + string.Join(',', values) + "}";
    }

    private static bool IsPermissionOverride(string arg) => arg.Split('=', 2)[0] is "--" or "--permission-mode" or
        "--permission-prompt-tool" or "--dangerously-skip-permissions" or "--allow-dangerously-skip-permissions" or
        "--allowedTools" or "--allowed-tools" or "--input-format" or "--output-format" or "--replay-user-messages" or
        "--continue" or "-c" or "--resume" or "-r" or "--session-id";

    internal static string PermissionMode(ProviderTurnRequest request) => request.InteractionMode == InteractionMode.Plan ? "plan"
        : request.RuntimeMode == RuntimeMode.AutoAcceptEdits ? "acceptEdits" : "default";

    private static string DescribeAction(JsonElement body, JsonElement input) => string.Join("\n", new[]
    {
        body.Text("description"), body.Text("blocked_path"), input.GetRawText(), body.Text("decision_reason")
    }.Where(value => !string.IsNullOrWhiteSpace(value)));

    internal static string BuildApprovalReply(string id, JsonElement input, ProviderApprovalDecision decision) =>
        ControlReply(id, "success", "\"response\":" + (decision == ProviderApprovalDecision.AllowOnce
            ? "{\"behavior\":\"allow\",\"updatedInput\":" + input.GetRawText() + "}"
            : "{\"behavior\":\"deny\",\"message\":\"Permission was not granted for this tool call.\"}"));

    private static string ControlReply(string id, string subtype, string payload) =>
        "{\"type\":\"control_response\",\"response\":{\"subtype\":" + ProviderWire.Quote(subtype) +
        ",\"request_id\":" + ProviderWire.Quote(id) + "," + payload + "}}";

    private static string RemoveClaudeMetering(JsonElement diagnostic)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var property in diagnostic.EnumerateObject())
                if (property.Name is not ("usage" or "modelUsage")) property.WriteTo(writer);
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static bool HasClaudeTerminalApiFailure(JsonElement result)
    {
        var reason = result.Text("terminal_reason");
        if (reason == "api_error") return true;
        // An abort belongs to the existing Stop/steer path, even if it carries
        // an HTTP status retained from an earlier attempt.
        if (reason is "aborted_tools" or "aborted_streaming" or "interrupt" or "interrupted" or "canceled" or "cancelled")
            return false;
        var status = result.Field("api_error_status");
        return status.ValueKind == JsonValueKind.Number && status.TryGetInt32(out var code) && code is >= 400 and <= 599;
    }

    public static ProviderStreamEvent? ParseClaudeNdjsonLine(string jsonLine) =>
        ParseClaudeNdjsonLine(jsonLine, false, out _);

    private static ProviderStreamEvent? ParseClaudeNdjsonLine(string jsonLine, bool streamedText, out bool partialText)
    {
        partialText = false;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp))
                return null;

            var type = typeProp.GetString();
            if (type == "stream_event" && root.TryGetProperty("event", out var update) &&
                update.TryGetProperty("delta", out var delta))
            {
                if (delta.TryGetProperty("text", out var text))
                {
                    partialText = true;
                    return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, text.GetString() ?? "");
                }
                if (delta.TryGetProperty("thinking", out var thought))
                    return new ProviderStreamEvent(ProviderStreamEventKind.ReasoningDelta, thought.GetString() ?? "");
            }
            if (type == "result")
            {
                // Some SDK errors arrive in success-shaped results. Never
                // present their raw diagnostic as an assistant reply.
                if (HasClaudeTerminalApiFailure(root))
                    return new ProviderStreamEvent(ProviderStreamEventKind.Error, "Claude API 请求失败。");
                if (root.TryGetProperty("is_error", out var failed) && failed.ValueKind == JsonValueKind.True)
                    return new ProviderStreamEvent(ProviderStreamEventKind.Error, RemoveClaudeMetering(root));
            }
            if (type == "assistant" &&
                root.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    if (!streamedText && block.TryGetProperty("type", out var bt) && bt.GetString() == "text" &&
                        block.TryGetProperty("text", out var textProp))
                    {
                        return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, textProp.GetString() ?? string.Empty);
                    }
                    if (block.TryGetProperty("type", out var bt2) && bt2.GetString() == "tool_use" &&
                        block.TryGetProperty("name", out var nameProp))
                    {
                        return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallStarted, nameProp.GetString() ?? "tool", nameProp.GetString());
                    }
                }
            }
            if (type == "result" && root.TryGetProperty("result", out var resProp))
            {
                return new ProviderStreamEvent(ProviderStreamEventKind.Completed, resProp.GetString() ?? string.Empty);
            }
        }
        catch (JsonException) { }
        return null;
    }
}

public sealed partial class CodexCliDriver : IStreamingProviderDriver
{
    public ProviderDriverKind Kind => ProviderDriverKind.Codex;
    public string DisplayName => "Codex";

    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BuiltInProviderCatalog.GetDefaultInstances().First(p => p.Driver == Kind));

    public static ProviderStreamEvent? ParseCodexJsonlLine(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp))
                return null;

            var type = typeProp.GetString();
            if (type is "error" or "turn.failed")
                return new ProviderStreamEvent(ProviderStreamEventKind.Error, root.GetRawText());
            if ((type is "item.started" or "item.completed") && root.TryGetProperty("item", out var item))
            {
                if (type == "item.completed" && item.TryGetProperty("type", out var it) && it.GetString() == "agent_message" &&
                    item.TryGetProperty("text", out var txt))
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, txt.GetString() ?? string.Empty, StartsMessage: true);
                }
                if (type == "item.completed" && item.TryGetProperty("type", out var reason) &&
                    reason.GetString() == "reasoning" && item.TryGetProperty("text", out var thought))
                    return new ProviderStreamEvent(ProviderStreamEventKind.ReasoningDelta, thought.GetString() ?? "", ActivityId: Text(item, "id"),
                        ReplacesMessage: true);
                if (item.TryGetProperty("type", out var it2) && it2.GetString() == "command_execution" &&
                    item.TryGetProperty("command", out var cmd))
                {
                    var exitCode = item.TryGetProperty("exit_code", out var exit) &&
                        exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out var code) ? code : (int?)null;
                    var output = Text(item, "aggregated_output");
                    return new ProviderStreamEvent(
                        type == "item.started" ? ProviderStreamEventKind.ToolCallStarted : ProviderStreamEventKind.ToolCallCompleted,
                        cmd.GetString() ?? "", "shell",
                        TimelineToolOutput.RetainCommandTail(output), ActivityId: Text(item, "id"), Activity: ActivityKind.Command,
                        ToolFailed: type == "item.completed" && (Text(item, "status") == "failed" ||
                            TimelineToolOutput.CommandIndicatesFailure(exitCode, output)));
                }
                if (Text(item, "type") == "file_change" && item.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array)
                {
                    var files = changes.EnumerateArray().Select(change => Text(change, "path"))
                        .OfType<string>().Where(path => path.Length > 0).ToArray();
                    return new ProviderStreamEvent(type == "item.started" ? ProviderStreamEventKind.ToolCallStarted : ProviderStreamEventKind.ToolCallCompleted,
                        string.Join("\n", files), "file_change", ActivityId: Text(item, "id"), Activity: ActivityKind.FileEdit, ChangedFiles: files);
                }
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
