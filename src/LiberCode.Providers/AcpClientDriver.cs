using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;
using ActivityKind = LiberCode.Contracts.ActivityKind;

namespace LiberCode.Providers;

internal enum AcpInitializeContract { Malformed, LegacyV1, V1, V2, UnsupportedVersion }

/// <summary>
/// Standard Agent Client Protocol (ACP) JSON-RPC 2.0 over stdio driver.
/// Supports Antigravity (agy) and any custom ACP-compliant agent in the ACP Registry.
/// </summary>
public sealed partial class AcpClientDriver : IStreamingProviderDriver
{
    private readonly string _executable;
    private readonly IReadOnlyList<string> _baseArgs;

    public ProviderDriverKind Kind { get; }
    public string DisplayName { get; }

    public AcpClientDriver(
        ProviderDriverKind kind = ProviderDriverKind.Antigravity,
        string displayName = "Antigravity",
        string executable = "agy",
        IReadOnlyList<string>? baseArgs = null)
    {
        Kind = kind;
        DisplayName = displayName;
        _executable = executable;
        _baseArgs = baseArgs ?? ["acp"];
    }

    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BuiltInProviderCatalog.GetDefaultInstances().First(p => p.Driver == Kind));

    public static bool CanAttemptManagedAntigravityResume(ProviderLaunch? launch) =>
        AntigravityUsageLimit.ManagedProfile(launch) is not null;

    public IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
        CancellationToken cancellationToken = default) => ExecuteAcpTurnAsync(request, null, cancellationToken);

    // Called only after OpenCodeDriver authenticated its own local v2 server process.
    internal IAsyncEnumerable<ProviderStreamEvent> ExecuteOpenCodeFormsTurnAsync(ProviderTurnRequest request,
        string ownedQuestionAttachmentRoot, CancellationToken ct) =>
        ExecuteAcpTurnAsync(request, ownedQuestionAttachmentRoot, ct);

    private async IAsyncEnumerable<ProviderStreamEvent> ExecuteAcpTurnAsync(ProviderTurnRequest request,
        string? ownedQuestionAttachmentRoot,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var openCodeForms = Kind == ProviderDriverKind.OpenCode && ownedQuestionAttachmentRoot is not null &&
            OpenCodeDriver.UsesOwnedServer(request.Launch, request.Configuration, request.RuntimeMode,
                request.InteractionMode, request.IsDelegated) ? new OpenCodeAcpForms() : null;
        if ((Kind is ProviderDriverKind.Fx or ProviderDriverKind.Kiro) &&
            (request.RequireExactResume || !string.IsNullOrEmpty(request.ResumeSessionId)))
        {
            yield return new(ProviderStreamEventKind.Error, "无法确认原会话可续接，未发送消息，也未新建会话。");
            yield break;
        }
        if (Kind == ProviderDriverKind.Antigravity && request.RequireExactResume &&
            (!CanAttemptManagedAntigravityResume(request.Launch) || !ProviderSessionCheckpoint.IsNativeSessionId(request.ResumeSessionId)))
        {
            yield return new(ProviderStreamEventKind.Error, "Antigravity 原会话不可用，未发送消息，也未新建会话。");
            yield break;
        }
        if (Kind == ProviderDriverKind.OpenCode && request.Configuration?.ServerUrl is { Length: > 0 })
        {
            await foreach (var item in OpenCodeServerTurn.ExecuteAsync(request, cancellationToken)) yield return item;
            yield break;
        }
        if (request.Configuration?.AcpV2Preview == true)
        {
            await using var preview = ExecutePreviewTurnAsync(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (await MovePreviewAsync(preview, cancellationToken) is { } item)
            {
                yield return item;
                if (item.Kind == ProviderStreamEventKind.Error) yield break;
            }
            yield break;
        }
        if (request.InteractionMode == InteractionMode.Plan && Kind != ProviderDriverKind.OpenCode)
        {
            yield return new(ProviderStreamEventKind.Error, "此 ACP 适配器没有可验证的计划模式，未启动会话。");
            yield break;
        }
        if (request.InteractionMode == InteractionMode.Plan && (request.Command is not null || request.Prompt.TrimStart().StartsWith('/')))
        {
            yield return new(ProviderStreamEventKind.Error, "OpenCode ACP 的自定义命令可能切换执行模式，计划会话只接受普通消息。");
            yield break;
        }
        if (request.IsDelegated && (request.RuntimeMode != RuntimeMode.FullAccess || request.InteractionMode == InteractionMode.Plan))
        {
            yield return new(ProviderStreamEventKind.Error, "此 ACP 适配器无法执行受限委派会话。");
            yield break;
        }
        if ((Kind is ProviderDriverKind.AcpRegistry or ProviderDriverKind.OpenCode) && request.InteractionMode != InteractionMode.Plan &&
            request.RuntimeMode is RuntimeMode.ApprovalRequired or RuntimeMode.AutoAcceptEdits)
        {
            yield return new(ProviderStreamEventKind.Error, "此 ACP 智能体无法保证所选审批模式。可用模式由智能体的原生权限规则决定。");
            yield break;
        }
        var standardLaunch = Kind is ProviderDriverKind.OpenCode or ProviderDriverKind.Kiro or ProviderDriverKind.Grok or ProviderDriverKind.Fx;
        if (standardLaunch && request.Launch?.Arguments.Count > 0)
        {
            yield return new(ProviderStreamEventKind.Error, "ACP 会话需要使用提供方的标准启动参数。");
            yield break;
        }
        var psi = new ProcessStartInfo(request.Launch?.Executable ?? _executable)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        request.Launch?.Apply(psi);
        if (Kind == ProviderDriverKind.Grok)
        {
            psi.ArgumentList.Add("--permission-mode");
            psi.ArgumentList.Add(request.RuntimeMode == RuntimeMode.Auto ? "auto" : "default");
        }
        if (request.Launch is null || standardLaunch)
            foreach (var arg in _baseArgs) psi.ArgumentList.Add(arg);

        Process? proc = null;
        string? startError = null;
        try
        {
            proc = Process.Start(ProviderSetup.WrapRemote(psi, request.Launch));
        }
        catch (Exception ex)
        {
            startError = $"无法启动 `{_executable}` ACP 进程：{ex.Message}";
        }

        if (startError is not null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, startError);
            yield break;
        }

        if (proc is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, $"无法启动 `{_executable}` ACP 进程。");
            yield break;
        }

        using (proc)
        {
            using var stop = cancellationToken.Register(() => ProviderProcess.Stop(proc));
            var stderr = proc.StandardError.ReadToEndAsync(cancellationToken);
            var promptTerminalObserved = 0;
            AntigravityPromptFollowUp? followUp = null;
            await using var output = new ProviderLineReader(proc.StandardOutput, cancellationToken, (line, approvals) =>
            {
                var frame = Parse(line);
                openCodeForms?.Observe(frame);
                if (!frame.IsResponse(3)) return;
                var live = Volatile.Read(ref followUp);
                live?.ObserveInitialTerminal();
                if (live?.HasCommittedFollowUp == true) return;
                approvals.Close();
                Volatile.Write(ref promptTerminalObserved, 1);
            });
            var writer = proc.StandardInput;
            // Serialize running writes including server-request replies and session/prompt.
            // This semaphore does not allocate an OS handle or outlive its run's references.
            var runningWrites = new SemaphoreSlim(1);
            async Task<bool> WriteRunningAsync(string wire, Func<bool> canWrite, CancellationToken ct)
            {
                await runningWrites.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    if (!canWrite()) return false;
                    await SendAsync(writer, wire, ct).ConfigureAwait(false);
                    return true;
                }
                finally { runningWrites.Release(); }
            }
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (request.Launch?.Remote is not null)
                    yield return new(ProviderStreamEventKind.StartupPhase, "connecting");
                using var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                setup.CancelAfter(TimeSpan.FromSeconds(60));
                var initialize = openCodeForms is null ? BuildInitializeRequest(1)
                    : WrapRequest(1, "\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":1,\"clientCapabilities\":{\"elicitation\":{\"form\":{}}}}");
                await SendAsync(writer, initialize, setup.Token);
                var initialized = await ReadResponseAsync(output, writer, 1, setup.Token);
                if (!SupportsInitializeResponse(initialized))
                {
                    yield return new(ProviderStreamEventKind.Error, "ACP 智能体返回了不受支持的协议版本，未发送消息。");
                    yield break;
                }
                var imageCapability = ReadImageCapability(initialized);
                if (request.Attachments?.Any(item => item.IsImage) == true && imageCapability != true)
                {
                    yield return new(ProviderStreamEventKind.Error, imageCapability == false
                        ? "此 ACP 智能体不接受图像附件。"
                        : "无法确认此 ACP 智能体是否支持图像附件，未发送消息。");
                    yield break;
                }
                var canResumeAntigravity = Kind == ProviderDriverKind.Antigravity &&
                    CanAttemptManagedAntigravityResume(request.Launch) && SupportsAntigravityResume(initialized);
                JsonElement session;
                string? sessionId;
                if (Kind == ProviderDriverKind.Antigravity && request.ResumeSessionId is { } resumeId)
                {
                    if (!canResumeAntigravity || !ProviderSessionCheckpoint.IsNativeSessionId(resumeId))
                    {
                        yield return new(ProviderStreamEventKind.Error, "Antigravity 未提供可确认的会话续接，未发送消息，也未新建会话。");
                        yield break;
                    }
                    await SendAsync(writer, BuildAntigravityResumeRequest(resumeId, request.WorkingDirectory, request.Orchestrator), setup.Token);
                    string? state = null;
                    session = await ReadResponseAsync(output, writer, 2, setup.Token, resumeId, value => state = value);
                    if (!ConfirmsExactAntigravityResume(session, resumeId, state))
                    {
                        yield return new(ProviderStreamEventKind.Error, "Antigravity 未确认原会话空闲可用，未发送消息，也未新建会话。");
                        yield break;
                    }
                    sessionId = resumeId;
                }
                else
                {
                    await SendAsync(writer, BuildSessionNewRequest(2, request.WorkingDirectory, request.Orchestrator), setup.Token);
                    session = await ReadResponseAsync(output, writer, 2, setup.Token);
                    sessionId = session.Text("sessionId");
                }
                if (string.IsNullOrWhiteSpace(sessionId))
                {
                    yield return new(ProviderStreamEventKind.Error, "ACP 未返回有效的会话 ID，未发送消息。");
                    yield break;
                }
                var modelId = request.Selection.ModelId;
                if (Kind == ProviderDriverKind.Fx && ResolveFxModelChoice(session, modelId) is { Backend: { } backend } choice)
                {
                    var current = FindOptionById(session, "provider").Text("currentValue");
                    if (backend != current)
                    {
                        await SendAsync(writer, ConfigRequest(sessionId, "provider", backend, 8), setup.Token);
                        var changed = await ReadResponseAsync(output, writer, 8, setup.Token);
                        if (FindOptionById(changed, "provider").Text("currentValue") != backend)
                        {
                            yield return new(ProviderStreamEventKind.Error, "fx 未确认切换到所选后端，未发送消息。");
                            yield break;
                        }
                        session = changed;
                    }
                    modelId = choice.Model;
                }
                JsonElement kiroAdvert = default;
                void ReadKiroAdvert(JsonElement candidate)
                {
                    if (Kind == ProviderDriverKind.Kiro &&
                        FindKiroModelOption(candidate).Text("currentValue") is { } current)
                        kiroAdvert = current == modelId ? candidate : default;
                }
                string? model;
                if (!(Kind switch
                {
                    ProviderDriverKind.Fx => TryBuildFxModelRequestBody(session, sessionId, modelId, out model),
                    ProviderDriverKind.Kiro => TryBuildKiroModelRequest(session, sessionId, modelId, out model),
                    _ => TryBuildModelRequestBody(session, sessionId, modelId, out model)
                }))
                {
                    yield return new(ProviderStreamEventKind.Error, "ACP 智能体未提供所选模型，未发送消息。");
                    yield break;
                }
                if (model is not null)
                {
                    await SendAsync(writer, WrapModelRequest(4, model), setup.Token);
                    var selectedModel = await ReadResponseAsync(output, writer, 4, setup.Token,
                        configSession: Kind == ProviderDriverKind.Kiro ? sessionId : null,
                        onConfig: Kind == ProviderDriverKind.Kiro ? ReadKiroAdvert : null);
                    if (!HasNoReportedModelConflict(selectedModel, modelId) ||
                        Kind == ProviderDriverKind.Fx && FindOptionById(selectedModel, "model").Text("currentValue") is { } confirmedModel &&
                        confirmedModel != modelId ||
                        Kind == ProviderDriverKind.Kiro &&
                        (selectedModel.ValueKind != JsonValueKind.Object ||
                            FindKiroModelOption(selectedModel).Text("currentValue") is { } kiroModel && kiroModel != modelId))
                    {
                        yield return new(ProviderStreamEventKind.Error, "ACP 智能体没有切换到所选模型，未发送消息。");
                        yield break;
                    }
                    ReadKiroAdvert(selectedModel);
                    if (selectedModel.Field("configOptions").ValueKind == JsonValueKind.Array) session = selectedModel;
                    else if (Kind == ProviderDriverKind.Kiro) session = default; // The old model's effort choices are stale.
                }
                if (Kind == ProviderDriverKind.Kiro)
                {
                    // Keep Kiro supervised, including provider policy prompts in Full Access.
                    var autopilot = ConfigRequest(sessionId, "autopilot", "off", 5);
                    await SendAsync(writer, autopilot, setup.Token);
                    var supervised = await ReadResponseAsync(output, writer, 5, setup.Token,
                        onConfig: ReadKiroAdvert, configSession: sessionId);
                    ReadKiroAdvert(supervised);
                    if (model is null && kiroAdvert.ValueKind == JsonValueKind.Object) session = kiroAdvert;
                    if (model is not null && modelId is not ("" or "default") &&
                        !string.IsNullOrEmpty(request.Selection.Effort))
                    {
                        if (kiroAdvert.ValueKind == JsonValueKind.Undefined)
                            kiroAdvert = await WaitForKiroModelAdvertAsync(output, writer, sessionId, modelId, setup.Token);
                        session = kiroAdvert;
                    }
                }
                string[] requestedModes = (Kind, request.RuntimeMode, request.InteractionMode) switch
                {
                    (ProviderDriverKind.OpenCode, _, InteractionMode.Plan) => ["plan"],
                    (ProviderDriverKind.Antigravity, RuntimeMode.Auto, _) => ["auto", "default"],
                    (ProviderDriverKind.Antigravity, _, _) => ["default"],
                    (ProviderDriverKind.Fx, RuntimeMode.Auto, _) => ["auto", "code"],
                    (ProviderDriverKind.Fx, _, _) => ["ask"],
                    _ => []
                };
                if (requestedModes.Length > 0)
                {
                    var mode = BuildModeRequest(session, sessionId, requestedModes);
                    if (mode is null)
                    {
                        yield return new(ProviderStreamEventKind.Error, "ACP 智能体未声明所需的原生会话模式，未发送消息。");
                        yield break;
                    }
                    if (mode.Length > 0)
                    {
                        await SendAsync(writer, mode, setup.Token);
                        var selectedMode = await ReadResponseAsync(output, writer, 5, setup.Token);
                        if (selectedMode.Field("configOptions").ValueKind == JsonValueKind.Array) session = selectedMode;
                    }
                }
                foreach (var (category, value, requestId) in new[]
                {
                    ("thought_level", request.Selection.Effort, 6), ("speed", request.Selection.ServiceTier, 7)
                })
                {
                    if (string.IsNullOrEmpty(value)) continue;
                    var config = (Kind, category) switch
                    {
                        (ProviderDriverKind.Fx, "thought_level") => FindOptionById(session, "effort"),
                        (ProviderDriverKind.Kiro, "thought_level") => FindOptionById(session, "effortLevel"),
                        _ => FindSessionConfig(session, category)
                    };
                    if (Kind == ProviderDriverKind.Kiro && category == "thought_level" && config.Text("type") != "select")
                        continue;
                    if (config.Text("id") is not { Length: > 0 } configId ||
                        !EnumerateConfigChoices(config).Any(choice => choice.Text("value") == value))
                    {
                        // Kiro's catalog is versioned guidance, not proof of a live setting.
                        if (Kind == ProviderDriverKind.Kiro && category == "thought_level") continue;
                        yield return new(ProviderStreamEventKind.Error, "ACP 智能体未提供选定的模型选项，未发送消息。");
                        yield break;
                    }
                    if (config.Text("currentValue") == value) continue;
                    await SendAsync(writer, ConfigRequest(sessionId, configId, value, requestId), setup.Token);
                    var updated = await ReadResponseAsync(output, writer, requestId, setup.Token,
                        allowRejectedOption: Kind == ProviderDriverKind.Kiro && category == "thought_level");
                    if (updated.Field("configOptions").ValueKind == JsonValueKind.Array) session = updated;
                }
                yield return new(ProviderStreamEventKind.PermissionNotice, "ACP 会显示智能体提交的工具审批。工具和自动许可范围由智能体的原生策略决定。");
                if (request.Command is { } command)
                {
                    // ACP slash commands are sent as prompt content.
                    request = request with { Prompt = "/" + command + " " + (request.CommandArguments ?? "") };
                }
                if (Kind == ProviderDriverKind.Antigravity && CanAttemptManagedAntigravityResume(request.Launch) &&
                    request is { IsDelegated: false, ConversationOwnerId.Length: > 0, RegisterNativeSteer: not null,
                        NativeSteerRunId: { } run } && run != Guid.Empty &&
                    ProviderSessionCheckpoint.IsNativeSessionId(sessionId) && AntigravityPromptFollowUp.IsSupported(initialized))
                    Volatile.Write(ref followUp, new(request, sessionId, WriteRunningAsync, output.Disconnected));
                using var antigravityOutcome = AntigravityUsageLimit.Watch(Kind, request.Launch, sessionId);
                await SendAsync(writer, await ProviderAttachmentInput.AcpMessageAsync(request, sessionId, 3, cancellationToken), cancellationToken);
                if (canResumeAntigravity && ProviderSessionCheckpoint.IsNativeSessionId(sessionId))
                    yield return new(ProviderStreamEventKind.SessionIdentity, sessionId);
                setup.CancelAfter(Timeout.InfiniteTimeSpan);

                var approvalWriteUncertain = false;
                JsonElement initialResult = default;
                var searchInput = new AcpToolSearchInput();
                var openTools = new Dictionary<string, ProviderStreamEvent>(StringComparer.Ordinal);
                var commandProgress = new AcpCommandProgress();
                // Status-only admission reserves a slot while open, so its
                // tombstone cannot be lost to other completions at the cap.
                var terminalTools = new Dictionary<string, bool>(StringComparer.Ordinal);
                const int MaximumTerminalToolIds = 4096;
                while (await output.ReadAsync(cancellationToken) is { } line)
                {
                    if (approvalWriteUncertain) cancellationToken.ThrowIfCancellationRequested();
                    var root = Parse(line);
                    if (root.RpcId() is { } rpcId && root.Text("method") is { } method)
                    {
                        // Once delivery is uncertain, read only; there is no
                        // authority to replay the reply or start another approval.
                        if (approvalWriteUncertain) continue;
                        if (method == "elicitation/create" && openCodeForms is not null)
                        {
                            if (!openCodeForms.Claim(rpcId)) continue;
                            var input = root.Field("params");
                            var ownForm = root.Text("jsonrpc") == "2.0" && input.Text("sessionId") == sessionId;
                            var unsupportedUploadForm = false;
                            var question = ownForm
                                ? ProviderUserQuestion.ParseOpenCodeElicitation(rpcId, input, ownedQuestionAttachmentRoot!,
                                    out unsupportedUploadForm)
                                : null;
                            if (question is null)
                            {
                                if (openCodeForms.CanReply(rpcId))
                                {
                                    var action = unsupportedUploadForm
                                        ? "{\"action\":\"decline\"}" : "{\"action\":\"cancel\"}";
                                    await SendAsync(writer, RpcResult(rpcId, action), cancellationToken);
                                }
                                yield return new(ProviderStreamEventKind.UserQuestionUnavailable, "unsupported");
                                continue;
                            }
                            if (!openCodeForms.Activate(question)) continue;
                            using var wait = CancellationTokenSource.CreateLinkedTokenSource(output.Disconnected, cancellationToken);
                            wait.CancelAfter(TimeSpan.FromMinutes(5));
                            using var revoke = wait.Token.Register(question.Retire);
                            try
                            {
                                if (question.IsPending)
                                    yield return new(ProviderStreamEventKind.UserQuestionRequired, "", UserQuestion: question);
                                var answer = await question.TakeAnswerAsync(CancellationToken.None);
                                var replied = false;
                                if (!output.Disconnected.IsCancellationRequested && openCodeForms.CanReply(rpcId) &&
                                    (answer is null || question.TryBeginOpenCodeDelivery()))
                                {
                                    var wire = RpcResult(rpcId, answer ?? "{\"action\":\"cancel\"}");
                                    try
                                    {
                                        replied = await SendApprovalReplyOnceAsync(token => SendAsync(writer, wire, token),
                                            output.Disconnected, cancellationToken,
                                            () => !openCodeForms.CanReply(rpcId) || Volatile.Read(ref promptTerminalObserved) != 0);
                                        approvalWriteUncertain = !replied;
                                    }
                                    finally { if (answer is not null) question.ClearOpenCodeAttachmentMetadata(); }
                                }
                                yield return new(ProviderStreamEventKind.UserQuestionResolved, replied ? "" : "retired", UserQuestion: question);
                            }
                            finally { openCodeForms.Retire(question); }
                            continue;
                        }
                        if (method != "session/request_permission")
                        {
                            await WriteRunningAsync(RpcUnsupported(rpcId), static () => true, cancellationToken);
                            continue;
                        }
                        var body = root.Field("params");
                        var tool = body.Field("toolCall");
                        var allow = FindOption(body, "allow_once");
                        var approval = output.Approvals.Begin(rpcId, tool.Text("title") ?? tool.Text("kind") ?? "ACP tool",
                            DescribeTool(tool));
                        if (approval is null) continue;
                        if (body.Text("sessionId") != sessionId || request.InteractionMode == InteractionMode.Plan)
                            approval.Cancel();
                        else if (allow is null)
                        {
                            approval.Cancel();
                            yield return new(ProviderStreamEventKind.PermissionNotice, "ACP 未提供一次性授权选项，已拒绝该工具请求。");
                        }
                        else yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                        var decision = await approval.WaitAsync();
                        if (output.Approvals.CanReply(rpcId))
                            approvalWriteUncertain = !await SendApprovalReplyOnceAsync(
                                token => WriteRunningAsync(BuildApprovalReply(rpcId, body, decision), static () => true, token),
                                output.Disconnected, cancellationToken, () => Volatile.Read(ref promptTerminalObserved) != 0);
                        if (approvalWriteUncertain) followUp?.ObserveInitialTerminal();
                        yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);
                        continue;
                    }
                    if (root.IsResponse(3))
                        initialResult = root;
                    else if (followUp?.ObserveFollowUpResponse(root) == true)
                    {
                        if (initialResult.ValueKind == JsonValueKind.Undefined) continue;
                        output.Approvals.Close();
                        Volatile.Write(ref promptTerminalObserved, 1);
                    }
                    if (initialResult.ValueKind != JsonValueKind.Undefined && followUp?.HasCommittedFollowUp != true)
                    {
                        root = initialResult;
                        var responseError = root.Field("error");
                        var registryLimit = AcpRegistryUsageLimit.ReadPromptError(Kind, request.Configuration?.RegistryAgentId, root);
                        var usageLimit = root.Text("jsonrpc") == "2.0" && responseError.ValueKind == JsonValueKind.Undefined
                            ? AntigravityUsageLimit.ReadTerminal(Kind, root.Field("result").Text("stopReason"),
                                antigravityOutcome, DateTimeOffset.UtcNow)
                            : null;
                        ProviderStreamEvent terminal = responseError.ValueKind != JsonValueKind.Undefined
                            ? new(ProviderStreamEventKind.Error, registryLimit is null
                                ? responseError.Text("message") ?? "ACP 未正常完成轮次。" : "Mistral Vibe 已达到用量限制。",
                                UsageLimit: registryLimit)
                            : approvalWriteUncertain && !IsSuccessfulPromptTerminalAfterUncertainApproval(root)
                                ? new(ProviderStreamEventKind.Error, "ACP 审批传输中断，未确认本轮完成。")
                                : usageLimit is not null
                                    ? new(ProviderStreamEventKind.Error, "Antigravity 已达到用量限制。", UsageLimit: usageLimit)
                                    : new(ProviderStreamEventKind.Completed, "");
                        if (terminal.Kind == ProviderStreamEventKind.Error)
                            foreach (var tool in FailedOpenTools(openTools, cancellationToken)) yield return tool;
                        cancellationToken.ThrowIfCancellationRequested();
                        yield return terminal;
                        yield break;
                    }
                    // Only notifications in this prompt's session belong to the
                    // visible turn. Do not surface unrelated JSON-RPC errors.
                    if (followUp?.ObserveReplyBoundary(root) == true)
                        yield return new(ProviderStreamEventKind.NativeFollowUpReplyBoundary, "");
                    followUp?.ObserveProgress(root);
                    if (root.Text("method") == "session/update" && root.Field("params").Text("sessionId") == sessionId)
                    {
                        var update = root.Field("params").Field("update");
                        if (commandProgress.TryObserveRunningUpdate(update, out var running))
                        {
                            if (running is { ActivityId: { } id })
                            {
                                openTools[id] = running;
                                yield return running;
                            }
                            continue;
                        }

                        if (ParseAcpNotificationLine(line, searchInput, Kind, includeOwnedProgress: true) is not { } evt) continue;
                        if (evt.ActivityId is { Length: > 0 and <= 512 } toolId && !toolId.Any(char.IsControl))
                        {
                            if (evt.Kind is ProviderStreamEventKind.ToolCallStarted or ProviderStreamEventKind.ToolCallCompleted &&
                                terminalTools.TryGetValue(toolId, out var completedStatusOnly) && completedStatusOnly)
                                continue;
                            if (evt is { Kind: ProviderStreamEventKind.ToolCallStarted, AcpToolStatus: null } &&
                                openTools.TryGetValue(toolId, out var tracked) && tracked.AcpToolStatus is not null)
                                continue;
                            // A status-only update may amend a tracked call, but must never
                            // create a new activity from an unknown or already retired ID.
                            if (evt.AcpToolStatus == AcpToolCallStatus.Pending)
                            {
                                if (openTools.Count >= 128 || terminalTools.Count >= MaximumTerminalToolIds ||
                                    terminalTools.ContainsKey(toolId) || !openTools.TryAdd(toolId, evt)) continue;
                                terminalTools.Add(toolId, false);
                                yield return evt;
                                continue;
                            }
                            if (evt.AcpToolStatus == AcpToolCallStatus.InProgress)
                            {
                                if (!openTools.TryGetValue(toolId, out var prior) ||
                                    prior.AcpToolStatus != AcpToolCallStatus.Pending) continue;
                                openTools[toolId] = prior = prior with { AcpToolStatus = AcpToolCallStatus.InProgress };
                                yield return prior;
                                continue;
                            }
                            if (evt.Kind == ProviderStreamEventKind.ToolCallCompleted)
                            {
                                openTools.Remove(toolId, out var prior);
                                var statusOnly = prior?.AcpToolStatus is not null;
                                if (statusOnly && prior is not null)
                                {
                                    terminalTools[toolId] = true;
                                    // Preserve terminal output, failure and other supplied
                                    // metadata. Carry the trusted display fields over only
                                    // when the exact terminal update omits them.
                                    evt = evt with
                                    {
                                        Text = string.IsNullOrEmpty(evt.Text) ? prior.Text : evt.Text,
                                        ToolName = evt.ToolName ?? (evt.Text.Length == 0 ? prior.ToolName : null),
                                        Activity = evt.Activity == ActivityKind.Tool && update.Text("kind") is null
                                            ? prior.Activity : evt.Activity,
                                        AcpToolStatus = update.Text("status") switch
                                        {
                                            "failed" => AcpToolCallStatus.Failed,
                                            "cancelled" => AcpToolCallStatus.Cancelled,
                                            _ => AcpToolCallStatus.Completed,
                                        },
                                    };
                                }
                                commandProgress.Complete(toolId);
                                if (!statusOnly && terminalTools.Count < MaximumTerminalToolIds)
                                    terminalTools.TryAdd(toolId, false);
                            }
                            else if (evt.Kind == ProviderStreamEventKind.ToolCallStarted && openTools.Count < 128 &&
                                terminalTools.Count < MaximumTerminalToolIds && !terminalTools.ContainsKey(toolId))
                            {
                                // Retain known terminal IDs until the stream ends. Once the
                                // bound is reached, don't guess about earlier untracked IDs.
                                if (openTools.TryAdd(toolId, evt) && update.Text("kind") == "execute")
                                    openTools[toolId] = evt = commandProgress.Start(toolId, evt, update);
                            }
                        }
                        yield return evt;
                    }
                }

                await proc.WaitForExitAsync(cancellationToken);
                var error = AcpStderrExcerpt.Sanitize(await stderr,
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    psi.Environment.TryGetValue("HOME", out var home) ? home : null,
                    psi.Environment.TryGetValue("USERPROFILE", out var userProfile) ? userProfile : null);
                foreach (var tool in FailedOpenTools(openTools, cancellationToken)) yield return tool;
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error,
                    $"ACP 在返回提示结果前退出（{proc.ExitCode}）。{error}");
            }
            finally
            {
                followUp?.Dispose();
                ProviderProcess.Stop(proc);
            }
        }
    }

    private static IEnumerable<ProviderStreamEvent> FailedOpenTools(Dictionary<string, ProviderStreamEvent> openTools,
        CancellationToken cancellationToken)
    {
        foreach (var tool in openTools.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return tool with
            {
                Kind = ProviderStreamEventKind.ToolCallCompleted, ToolFailed = true,
                AcpToolStatus = tool.AcpToolStatus is null ? null : AcpToolCallStatus.Failed,
            };
        }
    }

    internal static bool IsSuccessfulPromptTerminalAfterUncertainApproval(JsonElement frame) =>
        frame.Text("jsonrpc") == "2.0" && frame.IsResponse(3) &&
        frame.Field("error").ValueKind == JsonValueKind.Undefined &&
        frame.Field("result").Text("stopReason") == "end_turn";

    internal static string WrapModelRequest(int id, string body) => "{\"id\":" +
        id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + body + "}";

    internal static (string? Backend, string Model) ResolveFxModelChoice(JsonElement session, string slug)
    {
        var split = slug.IndexOf(':');
        if (split <= 0 || split >= slug.Length - 1) return (null, slug);
        var backend = slug[..split];
        var option = FindOptionById(session, "provider");
        return option.Text("currentValue") == backend ||
            EnumerateConfigChoices(option).Any(entry => entry.Text("value") == backend)
            ? (backend, slug[(split + 1)..]) : (null, slug);
    }

    private static JsonElement FindKiroModelOption(JsonElement session) =>
        FindOptionById(session, "model") is { ValueKind: JsonValueKind.Object } option
            ? option : FindSessionConfig(session, "model");

    private static bool TryBuildKiroModelRequest(JsonElement session, string sessionId, string modelId, out string? request)
    {
        request = null;
        if (modelId is "" or "default") return true;
        var option = FindKiroModelOption(session);
        if (option.Text("currentValue") == modelId) return true;
        // Kiro V3 accepts a documented "model" write before it publishes a model option and
        // validates unlisted model IDs natively. Effort, by contrast, requires live choices.
        var configId = option.Text("id") is { Length: > 0 } advertised ? advertised : "model";
        request = "\"jsonrpc\":\"2.0\",\"method\":\"session/set_config_option\",\"params\":{\"sessionId\":" +
            Quote(sessionId) + ",\"configId\":" + Quote(configId) + ",\"value\":" + Quote(modelId) + "}";
        return true;
    }

    private static async Task<JsonElement> WaitForKiroModelAdvertAsync(ProviderLineReader output, StreamWriter writer,
        string sessionId, string modelId, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            while (await output.ReadAsync(budget.Token) is { } line)
            {
                var frame = Parse(line);
                var choice = ReadAcpConfigUpdate(frame, sessionId);
                if (FindKiroModelOption(choice).Text("currentValue") == modelId) return choice;
                await RejectSetupRequestAsync(output, writer, frame, budget.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return default;
    }

    private static JsonElement ReadAcpConfigUpdate(JsonElement frame, string? sessionId) =>
        sessionId is not null && frame.Text("method") == "session/update" &&
        frame.Field("params") is var body && body.Text("sessionId") == sessionId &&
        body.Field("update") is var update && update.Text("sessionUpdate") == "config_option_update"
            ? update : default;

    private static bool TryBuildFxModelRequestBody(JsonElement session, string sessionId, string model,
        out string? request)
    {
        request = null;
        if (model is "" or "default") return true;
        if (FindOptionById(session, "model").ValueKind == JsonValueKind.Object)
        {
            if (FindOptionById(session, "model").Text("currentValue") != model)
                request = "\"jsonrpc\":\"2.0\",\"method\":\"session/set_config_option\",\"params\":{\"sessionId\":" +
                    Quote(sessionId) + ",\"configId\":\"model\",\"value\":" + Quote(model) + "}";
            return true;
        }
        return TryBuildModelRequestBody(session, sessionId, model, out request, requireEvidence: true);
    }

    private static JsonElement FindOptionById(JsonElement session, string id) =>
        session.Field("configOptions") is { ValueKind: JsonValueKind.Array } values
            ? values.EnumerateArray().FirstOrDefault(entry => entry.Text("id") == id && entry.Text("type") is "select" or null)
            : default;

    internal static bool TryBuildModelRequestBody(JsonElement session, string sessionId, string modelId,
        out string? request, bool requireEvidence = false)
    {
        request = null;
        if (modelId == "default") return true;
        if (string.IsNullOrWhiteSpace(modelId)) return !requireEvidence;
        var identity = "\"sessionId\":" + Quote(sessionId);
        var model = Quote(modelId);
        if (session.ValueKind != JsonValueKind.Object) return false;

        if (session.Field("configOptions") is { ValueKind: JsonValueKind.Array } options)
        {
            foreach (var option in options.EnumerateArray().Where(item => item.Text("category") == "model"))
            {
                var current = option.Field("currentValue");
                if (current.ValueKind == JsonValueKind.String && current.GetString() == modelId) return true;
                if (current.ValueKind is not (JsonValueKind.String or JsonValueKind.Undefined or JsonValueKind.Null) ||
                    option.Text("type") is not (null or "select") ||
                    option.Field("id").ValueKind != JsonValueKind.String ||
                    option.Text("id") is not { Length: > 0 } id ||
                    option.Field("options").ValueKind != JsonValueKind.Array ||
                    !EnumerateConfigChoices(option).Any(choice => choice.Text("value") == modelId))
                    return false;
                request = "\"jsonrpc\":\"2.0\",\"method\":\"session/set_config_option\",\"params\":{" + identity
                    + ",\"configId\":" + Quote(id) + ",\"value\":" + model + "}";
                return true;
            }
        }

        var catalog = session.Field("models");
        if (catalog.ValueKind == JsonValueKind.Object)
        {
            if (catalog.Text("currentModelId") == modelId) return true;
            if (catalog.Field("availableModels") is not { ValueKind: JsonValueKind.Array } available ||
                !available.EnumerateArray().Any(choice => choice.Text("modelId") == modelId))
                return false;
            request = "\"jsonrpc\":\"2.0\",\"method\":\"session/set_model\",\"params\":{" + identity + ",\"modelId\":" + model + "}";
            return true;
        }

        // Compatibility for v1 agents that do not publish a model catalog at all:
        // do not invent a switching method, and never attribute discovered options
        // to a named model when its identity cannot be verified.
        return (catalog.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) && !requireEvidence;
    }

    internal static bool HasNoReportedModelConflict(JsonElement result, string model)
    {
        if (result.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return true;
        if (result.ValueKind != JsonValueKind.Object) return false;
        var configs = result.Field("configOptions");
        if (configs.ValueKind == JsonValueKind.Array && configs.EnumerateArray().Any(item =>
            item.Text("category") == "model" && !Matches(item.Field("currentValue")))) return false;
        return Matches(result.Field("models").Field("currentModelId"));

        bool Matches(JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
            value.ValueKind == JsonValueKind.String && value.GetString() == model;
    }

    internal static bool SupportsAntigravityResume(JsonElement initializeResult) =>
        initializeResult.Field("agentCapabilities").Field("sessionCapabilities").Field("resume").ValueKind == JsonValueKind.Object;

    internal static bool ConfirmsExactAntigravityResume(JsonElement result, string session, string? observedState) =>
        result.ValueKind == JsonValueKind.Object &&
        (result.Field("sessionId").ValueKind == JsonValueKind.Undefined || result.Text("sessionId") == session) &&
        (observedState is null or "idle") &&
        (result.Field("state").ValueKind == JsonValueKind.Undefined || result.Text("state") == "idle");

    internal static string BuildAntigravityResumeRequest(string sessionId, string cwd, ProviderOrchestrator? orchestrator)
    {
        // Request ID 2 is bound to this native session on a new pipe. Resume
        // does not replay history; never use load or fresh session as a fallback.
        var servers = orchestrator is null ? "[]" : "[{\"name\":\"libercode\"," + orchestrator.AsStdioJson()[1..^1] + ",\"env\":[]}]";
        return WrapRequest(2, "\"jsonrpc\":\"2.0\",\"method\":\"session/resume\",\"params\":{\"sessionId\":" +
            Quote(sessionId) + ",\"cwd\":" + Quote(cwd) + ",\"mcpServers\":" + servers + "}");
    }

    private static async Task<JsonElement> ReadResponseAsync(ProviderLineReader output, StreamWriter writer, int expectedId, CancellationToken ct, string? synchronizedSession = null, Action<string?>? state = null,
        bool allowRejectedOption = false, Action<JsonElement>? onConfig = null, string? configSession = null)
    {
        while (await output.ReadAsync(ct) is { } line)
        {
            var frame = Parse(line);
            if (frame.IsResponse(expectedId))
            {
                if (synchronizedSession is not null && (frame.Text("jsonrpc") != "2.0" ||
                    frame.Field("error").ValueKind != JsonValueKind.Undefined)) return default;
                if (allowRejectedOption && frame.Text("jsonrpc") == "2.0" &&
                    frame.Field("error") is { ValueKind: JsonValueKind.Object } rejected &&
                    rejected.Field("code").ValueKind == JsonValueKind.Number)
                    return default;
                if (frame.Field("result") is { ValueKind: not JsonValueKind.Undefined } result) return result;
                throw new InvalidOperationException(frame.Field("error").Text("message") ?? "ACP 请求失败。");
            }
            if (state is not null && frame.Text("method") == "session/update" &&
                frame.Field("params") is var body && body.Text("sessionId") == synchronizedSession &&
                body.Field("update") is var update && update.Text("sessionUpdate") == "state_update")
                state(update.Text("state"));
            if (onConfig is not null && ReadAcpConfigUpdate(frame, configSession) is { ValueKind: JsonValueKind.Object } change)
                onConfig(change);
            await RejectSetupRequestAsync(output, writer, frame, ct);
        }
        throw new InvalidOperationException("ACP 进程在握手完成前退出。");
    }

    private static async ValueTask RejectSetupRequestAsync(ProviderLineReader output, StreamWriter writer, JsonElement frame, CancellationToken ct)
    {
        if (frame.RpcId() is not { } id || frame.Text("method") is not { } method ||
            output.Approvals.Begin(id, "", "") is not { } pending) return;
        pending.Cancel();
        await SendAsync(writer, method == "session/request_permission"
            ? BuildApprovalReply(id, frame.Field("params"), ProviderApprovalDecision.Cancelled) : RpcUnsupported(id), ct);
    }

    internal static string BuildApprovalReply(string id, JsonElement body, ProviderApprovalDecision decision)
    {
        var option = decision switch
        {
            ProviderApprovalDecision.AllowOnce => FindOption(body, "allow_once"),
            ProviderApprovalDecision.Deny => FindOption(body, "reject_once"),
            _ => null
        };
        return RpcResult(id, "{\"outcome\":" + (option is null ? "{\"outcome\":\"cancelled\"}"
            : "{\"outcome\":\"selected\",\"optionId\":" + Quote(option) + "}") + "}");
    }

    private static string? FindOption(JsonElement body, string kind) => body.Field("options") is { ValueKind: JsonValueKind.Array } options
        ? options.EnumerateArray().Where(item => item.Text("kind") == kind).Select(item => item.Text("optionId"))
            .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id)) : null;

    private static string DescribeTool(JsonElement tool) => string.Join("\n", new[]
    {
        tool.Text("kind"), tool.Field("rawInput").Describe(), tool.Field("locations").Describe(), tool.Field("content").Describe()
    }.Where(text => !string.IsNullOrWhiteSpace(text)));

    private static string ConfigRequest(string session, string config, string value, int id) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"session/set_config_option\",\"params\":{\"sessionId\":" + Quote(session) +
        ",\"configId\":" + Quote(config) + ",\"value\":" + Quote(value) + "}}";

    internal static AcpInitializeContract ReadInitializeContract(JsonElement initialized, int requestedVersion = 1)
    {
        if (requestedVersion is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(requestedVersion));
        if (initialized.ValueKind != JsonValueKind.Object) return AcpInitializeContract.Malformed;
        // Compatibility for older adapters only when we explicitly requested v1.
        if (!initialized.TryGetProperty("protocolVersion", out var version))
            return requestedVersion == 1 ? AcpInitializeContract.LegacyV1 : AcpInitializeContract.Malformed;
        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var negotiated) || negotiated <= 0)
            return AcpInitializeContract.Malformed;
        if (negotiated == 1) return AcpInitializeContract.V1;
        if (negotiated != 2 || requestedVersion != 2) return AcpInitializeContract.UnsupportedVersion;
        // Official v2 Preview, not just a v1-shaped response identifying itself as version 2.
        return initialized.Field("capabilities").ValueKind == JsonValueKind.Object
            && initialized.Field("info").ValueKind == JsonValueKind.Object
            && !string.IsNullOrWhiteSpace(initialized.Field("info").Text("name"))
            && !string.IsNullOrWhiteSpace(initialized.Field("info").Text("version"))
            ? AcpInitializeContract.V2 : AcpInitializeContract.Malformed;
    }

    internal static bool SupportsInitializeResponse(JsonElement initialized) =>
        ReadInitializeContract(initialized) is AcpInitializeContract.V1 or AcpInitializeContract.LegacyV1;

    internal static bool IsValidSessionSetup(JsonElement session, AcpInitializeContract contract)
    {
        if (string.IsNullOrWhiteSpace(session.Text("sessionId"))) return false;
        return contract switch
        {
            AcpInitializeContract.V1 or AcpInitializeContract.LegacyV1 => true,
            AcpInitializeContract.V2 =>
                (session.Field("configOptions").ValueKind is JsonValueKind.Undefined or JsonValueKind.Array) &&
                (session.Field("availableCommands").ValueKind is JsonValueKind.Undefined or JsonValueKind.Array),
            _ => false
        };
    }

    // Offline/opt-in Preview entry point. Deliberately negotiates and creates only an empty session:
    // neither login nor a prompt is ever dispatched. Callers own the connection and its timeout.
    internal static async Task<(AcpInitializeContract Contract, JsonElement Session)> StartPreviewSessionAsync(
        string cwd, Func<string, CancellationToken, Task<JsonElement>> request, CancellationToken ct, bool allowV1Downgrade = true)
    {
        // Reject an invalid workspace even before initialize. Building the request does not access disk.
        var sessionBody = BuildSessionNewBody(cwd, AcpInitializeContract.V2);
        ct.ThrowIfCancellationRequested();
        var initialize = await request(BuildInitializeBody(2), ct);
        var contract = ReadInitializeContract(initialize, requestedVersion: 2);
        if (contract != AcpInitializeContract.V2 && !(allowV1Downgrade && contract == AcpInitializeContract.V1))
            return (contract, default);
        ct.ThrowIfCancellationRequested();
        var session = await request(contract == AcpInitializeContract.V2 ? sessionBody : BuildSessionNewBody(cwd, contract), ct);
        return (contract, IsValidSessionSetup(session, contract) ? session : default);
    }

    internal static bool? ReadImageCapability(JsonElement initializeResult) =>
        initializeResult.Field("agentCapabilities").Field("promptCapabilities").Field("image").ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };

    internal static JsonElement FindSessionConfig(JsonElement session, string category) =>
        session.Field("configOptions") is { ValueKind: JsonValueKind.Array } configs
            ? configs.EnumerateArray().FirstOrDefault(config => config.Text("category") == category &&
                config.Text("type") is null or "select") : default;

    internal static IEnumerable<JsonElement> EnumerateConfigChoices(JsonElement config) =>
        config.Field("options") is { ValueKind: JsonValueKind.Array } choices
            ? choices.EnumerateArray().SelectMany(choice => choice.Field("options") is { ValueKind: JsonValueKind.Array } group
                ? group.EnumerateArray().ToArray() : [choice]) : [];

    private static string? BuildModeRequest(JsonElement session, string id, string[] preferred)
    {
        if (session.Field("configOptions") is { ValueKind: JsonValueKind.Array } configs)
            foreach (var config in configs.EnumerateArray())
                if (config.Text("category") == "mode" && config.Text("id") is { } key &&
                    config.Field("options") is { ValueKind: JsonValueKind.Array } choices)
                {
                    var advertised = choices.EnumerateArray().SelectMany(choice => choice.Field("options") is { ValueKind: JsonValueKind.Array } group
                        ? group.EnumerateArray().Select(value => value.Text("value")) : new[] { choice.Text("value") }).ToHashSet();
                    var target = preferred.FirstOrDefault(advertised.Contains);
                    if (target is not null) return config.Text("currentValue") == target ? "" : ConfigRequest(id, key, target, 5);
                }
        var modes = session.Field("modes");
        if (modes.Field("availableModes") is not { ValueKind: JsonValueKind.Array } available) return null;
        var mode = preferred.FirstOrDefault(candidate => available.EnumerateArray().Any(value => value.Text("id") == candidate));
        return mode is null ? null : modes.Text("currentModeId") == mode ? "" :
            "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"session/set_mode\",\"params\":{\"sessionId\":" +
            Quote(id) + ",\"modeId\":" + Quote(mode) + "}}";
    }

    public static string BuildInitializeRequest(int id) => WrapRequest(id, BuildInitializeBody(1));

    internal static string BuildInitializeBody(int version, bool terminalAuth = false)
    {
        const string info = "{\"name\":\"LiberCode\",\"version\":\"0.1.0\"}";
        return version switch
        {
            1 => "\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":1,\"clientInfo\":" + info +
                (terminalAuth ? ",\"clientCapabilities\":{\"auth\":{\"terminal\":true}}" : "") + "}",
            // Do not advertise capabilities with different v2 auth/permission semantics.
            2 when !terminalAuth => "\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":2,\"capabilities\":{},\"info\":" + info + "}",
            _ => throw new ArgumentOutOfRangeException(nameof(version))
        };
    }

    public static string BuildSessionNewRequest(int id, string cwd, ProviderOrchestrator? orchestrator = null) =>
        WrapRequest(id, BuildSessionNewBody(cwd, AcpInitializeContract.V1, orchestrator));

    internal static string BuildSessionNewBody(string cwd, AcpInitializeContract contract, ProviderOrchestrator? orchestrator = null)
    {
        if (contract is not (AcpInitializeContract.V1 or AcpInitializeContract.LegacyV1 or AcpInitializeContract.V2))
            throw new ArgumentOutOfRangeException(nameof(contract));
        if (contract == AcpInitializeContract.V2 && !Path.IsPathFullyQualified(cwd))
            throw new ArgumentException("ACP v2 needs an absolute session working directory.", nameof(cwd));
        // The preview makes stdio MCP opt-in by agent capability. Leave it disabled until below-startup
        // operations are version-aware; never silently remove a caller's orchestrator.
        if (contract == AcpInitializeContract.V2 && orchestrator is not null)
            throw new NotSupportedException("ACP v2 MCP startup integration is not enabled.");
        var servers = orchestrator is null ? "[]" : "[{\"name\":\"libercode\"," + orchestrator.AsStdioJson()[1..^1] + ",\"env\":[]}]";
        return "\"jsonrpc\":\"2.0\",\"method\":\"session/new\",\"params\":{\"cwd\":" +
            ProviderOrchestrator.Encode(cwd) + ",\"mcpServers\":" + servers + "}";
    }

    private static string WrapRequest(int id, string body) =>
        "{\"id\":" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + body + "}";

    public static string BuildSessionPromptRequest(int id, string prompt)
    {
        var escaped = JsonEncodedText.Encode(prompt).ToString();
        return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"session/prompt\",\"params\":{\"prompt\":[{\"type\":\"text\",\"text\":\"" + escaped + "\"}]}}";
    }

    internal sealed class AcpToolSearchInput
    {
        private const int MaximumRememberedCalls = 128;
        private readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal);

        internal string? Observe(JsonElement input, string? id, bool completed)
        {
            var path = ReadLocalSearchPath(input);
            if (id is not { Length: > 0 and <= 256 } || id.Any(char.IsControl)) return path;
            var empty = input.ValueKind == JsonValueKind.Undefined ||
                input.ValueKind == JsonValueKind.Object && !input.EnumerateObject().MoveNext();
            if (empty) path = _paths.GetValueOrDefault(id);
            if (completed || path is null)
                _paths.Remove(id);
            else if (_paths.Count < MaximumRememberedCalls || _paths.ContainsKey(id))
                _paths[id] = path;
            return path;
        }
    }

    private static string? ReadLocalSearchPath(JsonElement input)
    {
        var path = input.Text("path") ?? input.Text("filePath") ?? input.Text("file_path");
        return string.IsNullOrWhiteSpace(path) || path.Length > TimelineToolOutput.MaximumPathCharacters ||
            path.Any(char.IsControl) || path.Contains("://", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            input.Field("url").ValueKind != JsonValueKind.Undefined ? null : path;
    }

    private static string? AcpLocalGrepOutput(JsonElement update, string? path)
    {
        var hint = update.Text("name") ?? update.Text("title") ?? "";
        if (path is null || hint.Contains("glob", StringComparison.OrdinalIgnoreCase) ||
            hint.Contains("web", StringComparison.OrdinalIgnoreCase)) return null;

        var raw = update.Field("rawOutput");
        var text = raw.ValueKind == JsonValueKind.String ? raw.GetString() : raw.Text("text") ?? raw.Text("output");
        if (text is null && update.Field("content") is { ValueKind: JsonValueKind.Array } content)
        {
            // Accept only explicit ACP text content blocks, not structured or
            // linked tool output. Do not resolve anything in these labels.
            var buffer = new StringBuilder();
            foreach (var entry in content.EnumerateArray())
            {
                var block = entry.Field("content");
                if (entry.Text("type") != "content" || block.Text("type") != "text" ||
                    block.Text("text") is not { } value || buffer.Length + (long)value.Length + 1 > TimelineToolOutput.MaximumCharacters)
                    return null;
                if (buffer.Length > 0) buffer.Append('\n');
                buffer.Append(value);
            }
            text = buffer.ToString();
        }
        var knownGrep = hint.Equals("grep", StringComparison.OrdinalIgnoreCase) ||
            hint.StartsWith("grep ", StringComparison.OrdinalIgnoreCase) ||
            hint.Equals("search_file_content", StringComparison.OrdinalIgnoreCase);
        // Some local ACP tools called "search" return only a path list; a
        // filename like notes:12:draft is not a grep match by itself.
        return knownGrep || GrepOutput.HasMatchSummary(text)
            ? GrepOutput.FormatForTimeline(text, path)
            : TimelineToolOutput.RetainTail(text);
    }

    public static ProviderStreamEvent? ParseAcpNotificationLine(string jsonLine) =>
        ParseAcpNotificationLine(jsonLine, searchInput: null);

    internal static ProviderStreamEvent? ParseAcpNotificationLine(string jsonLine, AcpToolSearchInput? searchInput,
        ProviderDriverKind? driver = null, bool includeOwnedProgress = false)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;

            if (root.TryGetProperty("method", out var methodProp) && methodProp.GetString() == "session/update" &&
                root.TryGetProperty("params", out var p) &&
                p.TryGetProperty("update", out var update) &&
                update.TryGetProperty("sessionUpdate", out var kindProp))
            {
                var kind = kindProp.GetString();
                if (kind == "agent_message_chunk" &&
                    update.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("text", out var txt))
                {
                    // Empty ACP chunks can be transport keepalives, not transcript activity.
                    return txt.ValueKind == JsonValueKind.String && txt.GetString() is { Length: > 0 } text
                        ? new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, text,
                            MessageId: WorkField("messageId") is { Length: > 0 and <= 512 } id ? id : null)
                        : null;
                }

                if (kind == "agent_thought_chunk" &&
                    update.TryGetProperty("content", out var thought) &&
                    thought.TryGetProperty("text", out var ttxt))
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.ReasoningDelta, ttxt.GetString() ?? string.Empty);
                }

                // This is a passive label only. Never interpret arguments or claim a rendered page.
                var canonicalKiroLabel = (kind is "tool_call" or "tool_call_update") && driver == ProviderDriverKind.Kiro &&
                    WorkField("toolCallId") is { Length: > 0 and <= 512 } &&
                    update.Field("_meta").Field("kiro").Text("serverName") == "t3-code" &&
                    update.Field("rawInput").Text("tool_id") == "t3-code::html_render"
                    ? "t3-code.html_render" : null;
                if (kind == "tool_call" && (canonicalKiroLabel is not null || WorkField("title") is not null))
                {
                    if (WorkField("kind") == "search")
                        searchInput?.Observe(update.Field("rawInput"), WorkField("toolCallId"), completed: false);
                    var title = canonicalKiroLabel ?? WorkField("title");
                    return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallStarted, title ?? "tool", title,
                        ActivityId: WorkField("toolCallId"), Activity: WorkKind());
                }

                if (kind == "tool_call_update" && WorkField("kind") == "search" &&
                    WorkField("status") is ("pending" or "in_progress"))
                    searchInput?.Observe(update.Field("rawInput"), WorkField("toolCallId"), completed: false);

                if (includeOwnedProgress && kind == "tool_call_update" && WorkField("kind") != "execute" &&
                    WorkField("toolCallId") is { Length: > 0 and <= 512 } progressId && !progressId.Any(char.IsControl))
                {
                    if (WorkField("status") == "pending" && WorkField("title") is { Length: > 0 and <= 512 } pendingTitle &&
                        !string.IsNullOrWhiteSpace(pendingTitle) && !pendingTitle.Any(char.IsControl))
                    {
                        var rawInput = update.Field("rawInput");
                        var locations = update.Field("locations");
                        if (WorkField("kind") == "read" && pendingTitle == "Read File" &&
                            (rawInput.ValueKind == JsonValueKind.Undefined ||
                             rawInput.ValueKind == JsonValueKind.Object && !rawInput.EnumerateObject().MoveNext()) &&
                            (locations.ValueKind == JsonValueKind.Undefined ||
                             locations.ValueKind == JsonValueKind.Array && locations.GetArrayLength() == 0))
                            pendingTitle = "Read file"; // ACP's generic, pathless read placeholder.
                        return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallStarted, pendingTitle, pendingTitle,
                            ActivityId: progressId, Activity: WorkKind()) { AcpToolStatus = AcpToolCallStatus.Pending };
                    }
                    if (WorkField("status") == "in_progress")
                        return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallStarted, "", ActivityId: progressId)
                        { AcpToolStatus = AcpToolCallStatus.InProgress };
                }

                if (kind == "tool_call_update" && update.TryGetProperty("status", out var status) &&
                    status.ValueKind == JsonValueKind.String && status.GetString() is "completed" or "failed" or "cancelled")
                {
                    var input = update.Field("rawInput");
                    var typedSearch = WorkField("kind") == "search";
                    var path = searchInput is null ? ReadLocalSearchPath(input) :
                        searchInput.Observe(typedSearch ? input : default, WorkField("toolCallId"), completed: true);
                    var searchOutput = status.GetString() == "completed" && typedSearch
                        ? AcpLocalGrepOutput(update, path) : null;
                    var commandOutput = WorkField("kind") == "execute" &&
                        WorkField("toolCallId") is { Length: > 0 and <= 512 } && status.GetString() != "cancelled"
                        ? AcpPassiveToolOutput.ReadTerminalCommandTail(update) : null;
                    // Antigravity ACP v1 can mark an execute tool completed even when its
                    // process exits nonzero. Only project its typed status; don't retain raw output.
                    var exit = driver == ProviderDriverKind.Antigravity && status.GetString() == "completed" &&
                        WorkField("kind") == "execute" && WorkField("toolCallId") is { Length: > 0 and <= 512 }
                        ? update.Field("rawOutput").Field("exit_code") : default;
                    int? commandExitCode = exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out var exitCode)
                        ? exitCode : null;
                    return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallCompleted, canonicalKiroLabel ?? WorkField("title") ?? "",
                        ToolName: canonicalKiroLabel, Detail: searchOutput ?? commandOutput, ActivityId: WorkField("toolCallId"), Activity: WorkKind(),
                        ToolFailed: status.GetString() is "failed" or "cancelled" || commandExitCode is not null and not 0)
                    {
                        CommandExitCode = commandExitCode,
                    };
                }

                string? WorkField(string name) => update.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
                    ? field.GetString() : null;

                // ACP's title is freeform display text, not a tool name.
                ActivityKind WorkKind() => ToolActivityProjection.Classify(
                    WorkField("toolName") ?? update.Field("item").Text("tool"), WorkField("kind"));
            }

            if (root.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var errMsg))
            {
                return new ProviderStreamEvent(ProviderStreamEventKind.Error, errMsg.GetString() ?? "ACP error");
            }
        }
        catch (JsonException) { }
        return null;
    }
}

public sealed class ProviderRouter : IDisposable
{
    private readonly Dictionary<ProviderDriverKind, IStreamingProviderDriver> _drivers;
    private int _closed;

    public ProviderRouter()
    {
        _drivers = new Dictionary<ProviderDriverKind, IStreamingProviderDriver>
        {
            [ProviderDriverKind.Claude] = new ClaudeCliDriver(),
            [ProviderDriverKind.Codex] = new CodexCliDriver(),
            [ProviderDriverKind.Antigravity] = new AcpClientDriver(ProviderDriverKind.Antigravity, "Antigravity", "agy", ["acp"]),
            [ProviderDriverKind.AcpRegistry] = new AcpClientDriver(ProviderDriverKind.AcpRegistry, "ACP Registry", "acp-agent", []),
            [ProviderDriverKind.Cursor] = new GenericCliStreamingDriver(ProviderDriverKind.Cursor, "Cursor", "cursor-agent", r => ["--print", r.Prompt]),
            [ProviderDriverKind.OpenCode] = new OpenCodeDriver(),
            [ProviderDriverKind.Grok] = new AcpClientDriver(ProviderDriverKind.Grok, "Grok", "grok", ["agent", "stdio"]),
            [ProviderDriverKind.Kiro] = new AcpClientDriver(ProviderDriverKind.Kiro, "Kiro", "kiro-cli", ["acp", "--agent-engine=v3", "--auth-method=cli"]),
            [ProviderDriverKind.Fx] = new AcpClientDriver(ProviderDriverKind.Fx, "Fx", "fx", ["acp"]),
            [ProviderDriverKind.Pi] = new GenericCliStreamingDriver(ProviderDriverKind.Pi, "Pi", "pi", _ => []),
            [ProviderDriverKind.Muse] = new GenericCliStreamingDriver(ProviderDriverKind.Muse, "Muse", "muse", r => [r.Prompt])
        };
    }

    public IReadOnlyCollection<ProviderDriverKind> RegisteredDrivers => _drivers.Keys;

    public IStreamingProviderDriver? Resolve(ProviderDriverKind kind) =>
        Volatile.Read(ref _closed) == 0 && _drivers.TryGetValue(kind, out var driver) ? driver : null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        foreach (var driver in _drivers.Values)
            if (driver is IDisposable owned) owned.Dispose();
    }
}
