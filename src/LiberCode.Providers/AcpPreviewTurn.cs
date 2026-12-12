using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed partial class AcpClientDriver
{
    internal TimeProvider PreviewPromptTimeProvider { get; init; } = TimeProvider.System;
    internal TimeProvider PreviewBusyRetryTimeProvider { get; init; } = TimeProvider.System;
    private const int PreviewPromptRequestId = 3, PreviewPromptRetryRequestId = 7;
    internal Func<TimeSpan>? PreviewPromptAwakeNow { get; init; }
    private readonly ConcurrentDictionary<string, byte> _activePreviewOwners = new(StringComparer.Ordinal);

    private sealed class PreviewPromptOwner(ConcurrentDictionary<string, byte> active, string owner) : IDisposable
    {
        public void Dispose() => active.TryRemove(owner, out _);
    }

    private async IAsyncEnumerable<ProviderStreamEvent> ExecutePreviewTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var remote = request.Launch?.Remote is not null || request.Configuration?.RemoteHost.Length > 0;
        if (remote && (request.Launch is not { } launch ||
            !ProviderSetup.IsRegisteredRemoteAcpTurn(launch, request.WorkingDirectory, request.Configuration) ||
            request.Attachments?.Count > 0))
        {
            yield return PreviewError("SSH ACP v2 预览仅接受已登记设备项目目录中的纯文本轮次，不转发本机附件。未发送消息。");
            yield break;
        }
        var compact = request.ExplicitAcpCompaction && !remote && request.RequireExactResume &&
            !string.IsNullOrEmpty(request.ConversationOwnerId) &&
            ProviderSessionCheckpoint.IsNativeSessionId(request.ResumeSessionId) &&
            request.Prompt == "/compact" && request.Attachments is not { Count: > 0 };
        if (Kind != ProviderDriverKind.AcpRegistry || (request.ExplicitAcpCompaction && !compact) ||
            request.InteractionMode == InteractionMode.Plan || request.RuntimeMode != RuntimeMode.FullAccess ||
            request.IsDelegated || request.Orchestrator is not null || request.AdditionalWorkingDirectories?.Count > 0 ||
            request.Command is not null || (!compact && request.Prompt.TrimStart().StartsWith('/')) ||
            string.IsNullOrWhiteSpace(request.Prompt) || !remote && !Path.IsPathFullyQualified(request.WorkingDirectory) ||
            !string.IsNullOrEmpty(request.Selection.ServiceTier) ||
            request.Selection.Thinking is not null || request.Selection.Ultracode is not null ||
            !string.IsNullOrEmpty(request.Selection.ContextWindow))
        {
            yield return PreviewError("ACP v2 预览仅支持 ACP Registry 的全权限普通轮次，不支持附带设置或委派。未发送消息。");
            yield break;
        }

        var pictures = request.Attachments ?? [];
        if (pictures.Count > 4 || pictures.Any(file => file.MimeType is not ("image/png" or "image/jpeg" or "image/gif" or "image/webp") ||
                !Path.IsPathFullyQualified(file.FilePath)))
        {
            yield return PreviewError("ACP v2 预览最多接受 4 张本地 PNG、JPEG、GIF 或 WebP 图片，不支持其他附件。未发送消息。");
            yield break;
        }

        // Do not admit another prompt for the same application conversation
        // until this transport has settled and been disposed.
        var owner = request.ConversationOwnerId;
        if (!string.IsNullOrEmpty(owner) && !_activePreviewOwners.TryAdd(owner, 0))
        {
            yield return PreviewError("此 ACP v2 会话仍在处理当前消息，未发送新消息。");
            yield break;
        }
        using var ownership = string.IsNullOrEmpty(owner) ? null : new PreviewPromptOwner(_activePreviewOwners, owner);

        var psi = new ProcessStartInfo(request.Launch?.Executable ?? _executable)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        request.Launch?.Apply(psi);
        if (request.Launch is null)
            foreach (var arg in _baseArgs) psi.ArgumentList.Add(arg);

        using var process = StartPreviewProcess(ProviderSetup.WrapRemote(psi, request.Launch));
        if (process is null)
        {
            yield return PreviewError("无法启动 ACP v2 智能体。");
            yield break;
        }

        if (remote) yield return new(ProviderStreamEventKind.StartupPhase, "connecting");

        // Drain stderr without persisting tokens or private paths.
        using var drainLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, drainLifetime.Token);
        var frames = new ProviderStartupFrameReader(process.StandardOutput, maximumCharacters: 256 * 1024);
        var permissionState = new PreviewPermissionState();
        var busyRetry = request.ConfirmManualAcpBusyRetry is not null && !remote && !compact &&
            request.RequireExactResume && request.ResumeSessionId is { } retrySession &&
            ProviderSessionCheckpoint.IsNativeSessionId(retrySession) &&
            !string.IsNullOrEmpty(request.ConversationOwnerId) && pictures.Count == 0
            ? new PreviewBusyRetryFence(retrySession) : null;
        await using var output = new ProviderLineReader(frames.ReadStartupLineAsync, ct, (line, approvals) =>
        {
            busyRetry?.Observe(line);
            permissionState.Observe(line, approvals);
        });
        var writer = process.StandardInput;
        var submitted = false;
        var completed = false;
        string? sessionId = null;
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        setup.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            await SendAsync(writer, WrapRequest(1, BuildInitializeBody(2)), setup.Token);
            var initialized = await ReadPreviewResultAsync(output, writer, 1, null, null, setup.Token);
            if (ReadInitializeContract(initialized, 2) != AcpInitializeContract.V2)
            {
                yield return PreviewError("智能体未协商 ACP v2 预览协议。未发送消息；可关闭预览后使用 v1。");
                yield break;
            }

            if (pictures.Count > 0 && !SupportsPreviewPictures(initialized))
            {
                yield return PreviewError("此 ACP v2 智能体未声明支持图片输入。未发送消息。");
                yield break;
            }
            var encodedPictures = await ReadPreviewPicturesAsync(pictures, setup.Token);
            if (encodedPictures is null)
            {
                yield return PreviewError("无法读取 ACP v2 图片，或图片总大小超过 8 MiB。未发送消息。");
                yield break;
            }

            var resumeId = request.ResumeSessionId;
            var resuming = !string.IsNullOrWhiteSpace(resumeId);
            if (resuming && initialized.Field("capabilities").Field("session").ValueKind != JsonValueKind.Object)
            {
                yield return PreviewError("智能体未声明 v2 会话续接能力。未重发旧消息，也未开启新会话。");
                yield break;
            }

            string? synchronizedState = null;
            var compactCatalog = compact ? new PreviewCompactCatalog(resumeId!) : null;
            var body = resuming
                ? "\"jsonrpc\":\"2.0\",\"method\":\"session/resume\",\"params\":{\"sessionId\":" + Quote(resumeId!) +
                    ",\"cwd\":" + Quote(request.WorkingDirectory) + ",\"mcpServers\":[]}"
                : BuildSessionNewBody(request.WorkingDirectory, AcpInitializeContract.V2);
            await SendAsync(writer, WrapRequest(2, body), setup.Token);
            var resumeRejected = false;
            var session = await ReadPreviewResultAsync(output, writer, 2, resumeId,
                state => synchronizedState = state, setup.Token, resuming ? () => resumeRejected = true : null, compactCatalog);
            if (resuming)
            {
                if (resumeRejected)
                {
                    // The RPC failed before we reached session/prompt. Do not expose
                    // raw diagnostics or present this as an ambiguous submission.
                    yield return PreviewError("ACP v2 智能体拒绝恢复原会话。未发送消息，也未开启新会话。");
                    yield break;
                }
                if (synchronizedState != "idle" ||
                    session.ValueKind != JsonValueKind.Object ||
                    !ValidPreviewSessionLists(session) ||
                    session.Field("sessionId").ValueKind != JsonValueKind.Undefined && session.Text("sessionId") != resumeId)
                {
                    yield return PreviewError("ACP v2 未确认原会话空闲可用。未重发旧消息，也未开启新会话。");
                    yield break;
                }
                sessionId = resumeId;
                compactCatalog?.ObserveList(session.Field("availableCommands"), response: true);
            }
            else if (!IsValidSessionSetup(session, AcpInitializeContract.V2))
            {
                yield return PreviewError("ACP v2 未返回有效会话。未发送消息。");
                yield break;
            }
            else sessionId = session.Text("sessionId");

            var model = request.Selection.ModelId;
            var modelOption = ReadPreviewModelOption(session);
            var modelConfigId = modelOption.Text("configId");
            var confirmedModel = modelOption.Text("currentValue");
            if (model != "default")
            {
                if (modelConfigId is null || !EnumerateConfigChoices(modelOption).Any(choice => choice.Text("value") == model))
                {
                    yield return PreviewError("ACP v2 智能体未提供选定模型，未发送消息。");
                    yield break;
                }
                if (confirmedModel != model)
                {
                    session = await SetPreviewSelectAsync(output, writer, 4, sessionId!, modelConfigId, model, setup.Token, compactCatalog);
                    var selected = ReadPreviewModelOption(session);
                    if (selected.Text("configId") != modelConfigId || selected.Text("currentValue") != model)
                    {
                        yield return PreviewError("ACP v2 智能体未确认选定模型，未发送消息。");
                        yield break;
                    }
                    confirmedModel = model;
                }
            }

            if (!string.IsNullOrEmpty(request.Selection.Effort))
            {
                var effort = request.Selection.Effort;
                // Model switches can replace the effort option ID and its entire choice set.
                var option = ReadPreviewEffortOption(session);
                var effortConfigId = option.Text("configId");
                if (effortConfigId is null || !EnumerateConfigChoices(option).Any(choice => choice.Text("value") == effort))
                {
                    yield return PreviewError("ACP 智能体未提供选定的模型选项，未发送消息。");
                    yield break;
                }
                if (option.Text("currentValue") != effort)
                {
                    var updated = await SetPreviewSelectAsync(output, writer, 6, sessionId!, effortConfigId, effort, setup.Token, compactCatalog);
                    var selected = ReadPreviewEffortOption(updated);
                    var selectedModel = ReadPreviewModelOption(updated);
                    if (selected.Text("configId") != effortConfigId || selected.Text("currentValue") != effort)
                    {
                        yield return PreviewError("ACP 智能体未提供选定的模型选项，未发送消息。");
                        yield break;
                    }
                    if (confirmedModel is not null && (selectedModel.Text("configId") != modelConfigId ||
                        selectedModel.Text("currentValue") != confirmedModel))
                    {
                        yield return PreviewError("ACP v2 智能体未确认选定模型，未发送消息。");
                        yield break;
                    }
                }
            }

            if (compactCatalog is not null && !await ConfirmPreviewCompactAsync(output, writer, compactCatalog, setup.Token))
            {
                yield return new(ProviderStreamEventKind.Error, "目标 ACP 会话当前未确认可压缩。未发送命令。")
                { ResumeRefusal = ProviderResumeRefusal.AcpCompactUnsupported };
                yield break;
            }
            yield return new(ProviderStreamEventKind.PermissionNotice, "ACP v2 预览会询问客户端支持的前台工具授权。智能体原生权限由其自身配置决定。");
            // The permission notice yields back to the consumer. Confirm the
            // exact local authorization on the next MoveNext immediately
            // before any prompt write, not before that yield point.
            if (compact && request.ConfirmExplicitAcpCompaction?.Invoke() != true)
            {
                yield return new(ProviderStreamEventKind.Error, "目标 ACP 会话当前未确认可压缩。未发送命令。")
                { ResumeRefusal = ProviderResumeRefusal.AcpCompactUnsupported };
                yield break;
            }

            var promptRpcId = PreviewPromptRequestId;
            var promptKey = Guid.NewGuid().ToString("D");
            var prompt = BuildPreviewPrompt(request.Prompt, sessionId!, encodedPictures, promptRpcId, promptKey);
            permissionState.SetSession(sessionId!);
            using var antigravityOutcome = AntigravityUsageLimit.Watch(Kind, request.Launch, sessionId!);
            submitted = true; // On an interrupted write, receipt is still ambiguous; never resend.
            await using var inactivity = new AcpPromptInactivity(PreviewPromptTimeProvider, ct, PreviewPromptAwakeNow);
            if (busyRetry is not null && sessionId == request.ResumeSessionId) busyRetry.Arm();
            await SendAsync(writer, prompt, ct);
            if (initialized.Field("capabilities").Field("session").ValueKind == JsonValueKind.Object &&
                (Kind != ProviderDriverKind.Antigravity || CanAttemptManagedAntigravityResume(request.Launch)))
                yield return new(ProviderStreamEventKind.SessionIdentity, sessionId!);

            bool active = false;
            string? acceptedMessage = null, echoedMessage = null, stopReason = null;
            bool IsAcceptedEcho() => acceptedMessage is not null && acceptedMessage == echoedMessage;
            var messages = new PreviewMessages();
            var pendingText = new List<ProviderStreamEvent>();
            var pendingCharacters = 0;
            using var echoDeadline = CancellationTokenSource.CreateLinkedTokenSource(inactivity.ReadToken);
            var echoDeadlineArmed = false;
            while (await ReadPreviewConfirmationAwareAsync(output,
                IsAcceptedEcho() ? inactivity.ReadToken : echoDeadline.Token, ct) is { } line)
            {
                // A buffered update cannot bring an already retired prompt back.
                if (inactivity.Expired) break;
                var frame = Parse(line);
                if (frame.RpcId() is { } wireId && frame.Text("method") == "session/request_permission")
                {
                    var permission = frame.Field("params");
                    var approval = PreviewPermissionState.TryDescribe(permission, sessionId!, out var title, out var details)
                        ? output.Approvals.Begin(wireId, title, details) : null;
                    if (approval is null)
                    {
                        // An unseen, unsupported permission request never grants authority.
                        if (output.Approvals.Begin(wireId, "", "") is not null)
                            await SendAsync(writer, BuildApprovalReply(wireId, permission, ProviderApprovalDecision.Cancelled), ct);
                    }
                    else
                    {
                        var displayed = IsAcceptedEcho() && permissionState.CanAsk(wireId, permission);
                        if (!displayed) approval.Cancel();
                        else
                        {
                            inactivity.Pause();
                            yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                        }
                        var decision = await approval.WaitAsync();
                        if (displayed) inactivity.ObserveProgress();
                        if (output.Approvals.CanReply(wireId))
                            await permissionState.SendDecisionAsync(writer, wireId, permission, decision, output.Disconnected);
                        if (displayed) yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);
                    }
                    continue;
                }
                if (await AnswerPreviewRequestAsync(writer, frame, ct)) continue;
                if (frame.IsResponse(promptRpcId))
                {
                    if (AcpRegistryUsageLimit.ReadPromptError(Kind, request.Configuration?.RegistryAgentId, frame) is { } registryLimit)
                    {
                        yield return new(ProviderStreamEventKind.Error, "Mistral Vibe 已达到用量限制。", UsageLimit: registryLimit);
                        yield break;
                    }
                    if (promptRpcId == PreviewPromptRequestId && busyRetry is not null &&
                        sessionId == request.ResumeSessionId && acceptedMessage is null && echoedMessage is null &&
                        !active && stopReason is null && pendingText.Count == 0 && IsExactPreviewBusyRefusal(frame))
                    {
                        // A correlated refusal with no receipt is not a run
                        // to cancel while we are merely waiting to try again.
                        submitted = false;
                        inactivity.Pause();
                        using var retryLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, output.Disconnected);
                        var sameTransport = true;
                        try
                        {
                            await Task.Delay(TimeSpan.FromMinutes(1), PreviewBusyRetryTimeProvider, retryLifetime.Token);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                                                                 output.Disconnected.IsCancellationRequested)
                        {
                            sameTransport = false;
                        }
                        ct.ThrowIfCancellationRequested();

                        // Preserve the logical idempotency key. Only the wire
                        // response correlation changes on the one possible retry.
                        var retryPrompt = BuildPreviewPrompt(request.Prompt, sessionId!, encodedPictures,
                            PreviewPromptRetryRequestId, promptKey);
                        // Leave the pump free to record delivery while the
                        // foreground application checks its exact current route.
                        var permitted = sameTransport && !retryLifetime.IsCancellationRequested &&
                            request.ConfirmManualAcpBusyRetry?.Invoke() == true;
                        var attempt = permitted ? busyRetry.TryBeginRetry(
                            () => !retryLifetime.IsCancellationRequested,
                            () =>
                            {
                                submitted = true;
                                return SendAsync(writer, retryPrompt, retryLifetime.Token);
                            }) : null;
                        if (attempt is null)
                        {
                            yield return PreviewError("ACP 智能体仍在处理上一个请求。没有重发跟进消息。");
                            yield break;
                        }
                        // Once the write starts its result is uncertain until
                        // this exact second RPC is acknowledged. Never retry again.
                        await attempt;
                        promptRpcId = PreviewPromptRetryRequestId;
                        inactivity.ObserveProgress();
                        continue;
                    }
                    if (HasRpcError(frame) || frame.Field("result").Text("messageId") is not { Length: > 0 and <= 512 } acknowledged ||
                        acceptedMessage is not null && acceptedMessage != acknowledged)
                    {
                        yield return PreviewError("ACP v2 未确认接收消息，不会自动重发。");
                        yield break;
                    }
                    acceptedMessage = acknowledged;
                    if (echoedMessage is not null && !IsAcceptedEcho())
                    {
                        echoedMessage = null;
                        messages = new();
                        pendingText.Clear();
                        pendingCharacters = 0;
                    }
                }
                else if (frame.Text("method") == "session/update" && frame.Field("params").Text("sessionId") == sessionId)
                {
                    var update = frame.Field("params").Field("update");
                    var updateKind = update.Text("sessionUpdate");
                    if (updateKind is "user_message" or "user_message_chunk")
                    {
                        if (update.Text("messageId") is { Length: > 0 and <= 512 } echo && echo != echoedMessage &&
                            (acceptedMessage is null || acceptedMessage == echo))
                        {
                            // An ACK can arrive after output. Until the exact input echo is
                            // acknowledged, staged updates do not belong to this visible turn.
                            echoedMessage = echo;
                            pendingText.Clear();
                            pendingCharacters = 0;
                            messages = new();
                            // A previously idle transition belongs to work before this echo.
                            if (stopReason is not null)
                            {
                                active = false;
                                stopReason = null;
                            }
                        }
                    }
                    else if (updateKind == "state_update")
                    {
                        var state = update.Text("state");
                        if (state is "running" or "requires_action")
                        {
                            active = true;
                            stopReason = null;
                        }
                        else if (state == "idle" && active)
                            // After observed work, idle is definitive; stopReason is optional.
                            stopReason = update.Text("stopReason") ?? "end_turn";
                    }
                    // Buffer neither ownership nor data from a terminal before
                    // acknowledgement, even when the session and echo match.
                    else if (updateKind is "terminal_update" or "terminal_output_chunk")
                    {
                        if (IsAcceptedEcho() && active && stopReason is null &&
                            messages.Terminals.Observe(update, updateKind) is { } terminal)
                        {
                            inactivity.ObserveProgress();
                            yield return terminal;
                        }
                    }
                    // Dropping uncorrelated snapshots is safer than leaking old turns. In
                    // particular a resumed session may announce its prior running state.
                    else if (echoedMessage is not null && active && stopReason is null)
                    {
                        if (IsPreviewPromptProgress(updateKind)) inactivity.ObserveProgress();
                        if (!messages.Apply(update, out var textEvent))
                        {
                            yield return PreviewError("ACP v2 返回的消息过大，预览未继续读取。");
                            yield break;
                        }
                        if (textEvent is not null)
                        {
                            if (IsAcceptedEcho()) yield return textEvent;
                            else
                            {
                                var eventCharacters = textEvent.Text.Length + (textEvent.Plan is { } plan
                                    ? plan.ItemId.Length + plan.Steps.Sum(step => step.Text.Length) : 0);
                                if (pendingText.Count >= 4096 || eventCharacters > 2_000_000 - pendingCharacters)
                                {
                                    yield return PreviewError("ACP v2 在确认消息前返回了过多内容，未显示无法确认的回复。");
                                    yield break;
                                }
                                pendingCharacters += eventCharacters;
                                pendingText.Add(textEvent);
                            }
                        }
                    }
                }
                if (!echoDeadlineArmed && !IsAcceptedEcho() && (acceptedMessage is not null || stopReason is not null))
                {
                    echoDeadlineArmed = true;
                    echoDeadline.CancelAfter(TimeSpan.FromSeconds(5));
                }
                if (IsAcceptedEcho() && pendingText.Count > 0)
                {
                    foreach (var item in pendingText) yield return item;
                    pendingText.Clear();
                    pendingCharacters = 0;
                }
                if (IsAcceptedEcho() && stopReason is not null)
                {
                    completed = true;
                    foreach (var message in messages.ReasoningEvents()) yield return message;
                    var usageLimit = AntigravityUsageLimit.ReadTerminal(Kind, stopReason, antigravityOutcome, DateTimeOffset.UtcNow);
                    yield return usageLimit is not null
                        ? new(ProviderStreamEventKind.Error, "Antigravity 已达到用量限制。", UsageLimit: usageLimit)
                        : stopReason is "end_turn" or "max_tokens" or "max_turn_requests" or "refusal"
                            ? new(ProviderStreamEventKind.Completed, "")
                            : PreviewError(stopReason == "cancelled" ? "ACP v2 已取消本轮。" : "ACP v2 未正常完成本轮。");
                    yield break;
                }
            }
            ct.ThrowIfCancellationRequested();
            if (inactivity.Expired)
            {
                yield return PreviewError("ACP v2 在 15 分钟内没有本轮进展，已停止本轮。请发送下一条消息继续；不会自动重发。");
                yield break;
            }
            yield return !IsAcceptedEcho() && echoDeadlineArmed
                ? PreviewError("此智能体未按 ACP v2 预览协议确认本轮消息。已隐藏无法确认归属的回复，不会自动重发。")
                : PreviewError("ACP v2 连接中断，消息可能已送达；不会自动重发。");
        }
        finally
        {
            if (submitted && !completed && ct.IsCancellationRequested && sessionId is not null)
            {
                using var soft = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                try
                {
                    await SendAsync(writer, "{\"jsonrpc\":\"2.0\",\"method\":\"session/cancel\",\"params\":{\"sessionId\":" +
                        Quote(sessionId) + "}}", soft.Token);
                    await process.WaitForExitAsync(soft.Token);
                }
                catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
            }
            ProviderProcess.Stop(process);
            // The launcher may exit while a descendant still owns the pipe. Do not wait indefinitely.
            drainLifetime.CancelAfter(TimeSpan.FromMilliseconds(200));
            try { await drain.WaitAsync(TimeSpan.FromMilliseconds(300)); }
            catch (TimeoutException)
            {
                _ = drain.ContinueWith(static completedDrain => { _ = completedDrain.Exception; },
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
        }
    }

    internal static bool SupportsPreviewPictures(JsonElement initialized) =>
        initialized.Field("capabilities").Field("session").Field("prompt").Field("image").ValueKind == JsonValueKind.Object;

    private static async Task<IReadOnlyList<(string Mime, byte[] Image)>?> ReadPreviewPicturesAsync(
        IReadOnlyList<MessageAttachment> pictures, CancellationToken ct)
    {
        const int maximumBytes = 8 * 1024 * 1024;
        var result = new List<(string, byte[])>(pictures.Count);
        var remaining = maximumBytes;
        try
        {
            foreach (var picture in pictures)
            {
                var information = new FileInfo(picture.FilePath);
                if (!information.Exists || information.Length is <= 0 || information.Length > remaining ||
                    (information.Attributes & (FileAttributes.Device | FileAttributes.Directory)) != 0) return null;
                await using var input = new FileStream(picture.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var length = input.Length;
                if (length is <= 0 || length > remaining) return null;
                var bytes = new byte[(int)length];
                await input.ReadExactlyAsync(bytes, ct);
                var extra = new byte[1];
                if (await input.ReadAsync(extra.AsMemory(), ct) != 0) return null;
                result.Add((picture.MimeType, bytes));
                remaining -= bytes.Length;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        return result;
    }

    private static string BuildPreviewPrompt(string text, string sessionId,
        IReadOnlyList<(string Mime, byte[] Image)> pictures, int rpcId, string idempotencyKey)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("jsonrpc", "2.0");
            json.WriteNumber("id", rpcId);
            json.WriteString("method", "session/prompt");
            json.WriteStartObject("params");
            json.WriteString("sessionId", sessionId);
            json.WriteString("idempotencyKey", idempotencyKey);
            json.WriteStartArray("prompt");
            json.WriteStartObject();
            json.WriteString("type", "text");
            json.WriteString("text", text);
            json.WriteEndObject();
            foreach (var (mime, image) in pictures)
            {
                json.WriteStartObject();
                json.WriteString("type", "image");
                json.WriteString("mimeType", mime);
                json.WriteBase64String("data", image);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
    }

    private static async Task<ProviderStreamEvent?> MovePreviewAsync(IAsyncEnumerator<ProviderStreamEvent> preview, CancellationToken ct)
    {
        try { return await preview.MoveNextAsync() ? preview.Current : null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return PreviewError("ACP v2 操作超时，无法确认消息是否已送达；不会自动重发。");
        }
        catch (ProviderStartupOutputLimitException)
        {
            return PreviewError("ACP v2 输出超过预览限制，没有自动重发。");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or ArgumentException)
        {
            return PreviewError("ACP v2 连接中断，消息可能已送达；不会自动重发。");
        }
    }

    private static Process? StartPreviewProcess(ProcessStartInfo info)
    {
        try { return Process.Start(info); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    // Metadata announcements and session-level status do not count as prompt progress.
    private static bool IsPreviewPromptProgress(string? update) => update is
        "agent_message" or "agent_message_chunk" or "agent_thought" or "agent_thought_chunk" or
        "tool_call" or "tool_call_update" or "tool_call_content_chunk" or
        "terminal_output_chunk" or "terminal_update" or "plan" or "plan_update" or "plan_removed" or
        "compaction_update" or "compaction_summary_chunk";

    private static async ValueTask<string?> ReadPreviewConfirmationAwareAsync(ProviderLineReader output,
        CancellationToken readToken, CancellationToken requestToken)
    {
        try { return await output.ReadAsync(readToken); }
        catch (OperationCanceledException) when (!requestToken.IsCancellationRequested && readToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<JsonElement> ReadPreviewResultAsync(ProviderLineReader output, StreamWriter writer, int id,
        string? synchronizedSession, Action<string?>? state, CancellationToken ct, Action? rejected = null,
        PreviewCompactCatalog? compactCatalog = null)
    {
        while (await output.ReadAsync(ct) is { } line)
        {
            var frame = Parse(line);
            if (await AnswerPreviewRequestAsync(writer, frame, ct)) continue;
            compactCatalog?.Observe(frame);
            if (frame.IsResponse(id) && frame.Text("jsonrpc") == "2.0")
            {
                if (!HasRpcError(frame)) return frame.Field("result");
                rejected?.Invoke();
                return default;
            }
            if (state is not null && frame.Text("method") == "session/update" &&
                frame.Field("params").Text("sessionId") == synchronizedSession &&
                frame.Field("params").Field("update") is var update && update.Text("sessionUpdate") == "state_update")
                state(update.Text("state"));
        }
        return default;
    }

    private sealed class PreviewCompactCatalog(string sessionId)
    {
        internal bool? SupportsCompact { get; private set; }
        internal bool IsIdle { get; private set; }
        private bool _hasTargetNotification;

        internal void Observe(JsonElement frame)
        {
            if (frame.Text("jsonrpc") != "2.0" || frame.RpcId() is not null || frame.Text("method") != "session/update") return;
            var parameters = frame.Field("params");
            if (parameters.Text("sessionId") != sessionId) return;
            var update = parameters.Field("update");
            if (update.Text("sessionUpdate") == "state_update")
                IsIdle = update.Text("state") == "idle";
            else if (update.Text("sessionUpdate") == "available_commands_update")
                ObserveList(update.Field("availableCommands"), response: false);
        }

        internal void ObserveList(JsonElement list, bool response)
        {
            if (response && _hasTargetNotification) return;
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 256) return;
            var compact = false;
            foreach (var item in list.EnumerateArray())
            {
                if (item.Text("name") is not { Length: > 0 and <= 128 } name || name.Any(char.IsControl))
                    return;
                compact |= name == "compact";
            }
            SupportsCompact = compact;
            if (!response) _hasTargetNotification = true;
        }
    }

    private static async Task<bool> ConfirmPreviewCompactAsync(ProviderLineReader output, StreamWriter writer,
        PreviewCompactCatalog catalog, CancellationToken setupToken)
    {
        if (!catalog.IsIdle) return false;
        if (catalog.SupportsCompact is { } known) return known;
        using var grace = CancellationTokenSource.CreateLinkedTokenSource(setupToken);
        grace.CancelAfter(TimeSpan.FromMilliseconds(700));
        try
        {
            while (catalog.IsIdle && catalog.SupportsCompact is null && await output.ReadAsync(grace.Token) is { } line)
            {
                var frame = Parse(line);
                if (!await AnswerPreviewRequestAsync(writer, frame, grace.Token)) catalog.Observe(frame);
            }
        }
        catch (OperationCanceledException) when (grace.IsCancellationRequested && !setupToken.IsCancellationRequested) { }
        return catalog.IsIdle && catalog.SupportsCompact == true;
    }

    private static async Task<bool> AnswerPreviewRequestAsync(StreamWriter writer, JsonElement frame, CancellationToken ct)
    {
        if (frame.RpcId() is not { } id || frame.Text("method") is not { } method) return false;
        // Never select an allow option. The preview does not expose approval/elicitation interaction.
        await SendAsync(writer, method == "session/request_permission"
            ? RpcResult(id, "{\"outcome\":{\"outcome\":\"cancelled\"}}")
            : RpcUnsupported(id), ct);
        return true;
    }

    // Pump-side observation revokes foreground grants even while the iterator awaits a human.
    // Wire cancellation and disconnect must never turn into a late AllowOnce response.
    private sealed class PreviewPermissionState
    {
        private readonly object _gate = new();
        private string? _session;
        private bool _active;
        private bool _ended;
        private bool _hasBackground;
        private readonly Dictionary<string, bool> _permissionRequestIds = new(StringComparer.Ordinal);

        internal void SetSession(string session)
        {
            lock (_gate) _session = session;
        }

        internal bool CanAsk(string id, JsonElement request)
        {
            lock (_gate)
                return _active && !_ended && !_hasBackground && request.Text("sessionId") == _session &&
                    _permissionRequestIds.TryGetValue(id, out var cancelled) && !cancelled;
        }

        internal Task SendDecisionAsync(StreamWriter writer, string id, JsonElement request,
            ProviderApprovalDecision decision, CancellationToken ct)
        {
            // Start the write under the same lock used by Observe: a revocation already
            // processed by the reader cannot become a late grant between check and send.
            lock (_gate)
                return SendAsync(writer, BuildApprovalReply(id, request,
                    CanAsk(id, request) ? decision : ProviderApprovalDecision.Cancelled), ct);
        }

        internal void Observe(string line, ProviderApprovals approvals)
        {
            var frame = Parse(line);
            var body = frame.Field("params");
            var method = frame.Text("method");
            if (method == "$/cancel_request" && FormatRpcId(body.Field("requestId")) is { } id)
            {
                lock (_gate)
                {
                    if (!_permissionRequestIds.ContainsKey(id)) return;
                    _permissionRequestIds[id] = true;
                }
                approvals.Revoke(id);
                return;
            }
            if (method == "session/request_permission" && frame.RpcId() is { } permissionId)
            {
                lock (_gate)
                {
                    if (_session is not null && body.Text("sessionId") == _session && _permissionRequestIds.Count < 200)
                        _permissionRequestIds.TryAdd(permissionId, false);
                }
                return;
            }

            bool revoke = false;
            lock (_gate)
            {
                if (_session is null || body.Text("sessionId") != _session || frame.Text("method") != "session/update")
                    return;
                var update = body.Field("update");
                if (update.Text("sessionUpdate") != "state_update") return;
                var state = update.Text("state");
                if (state is "running" or "requires_action") _active = true;
                if (_active && (state is "idle" or "unknown")) _ended = true;
                if (update.Field("background") is { ValueKind: JsonValueKind.Array } background &&
                    background.GetArrayLength() > 0) _hasBackground = true;
                revoke = _ended || _hasBackground;
            }
            if (revoke) approvals.Revoke();
        }

        internal static bool TryDescribe(JsonElement permission, string session, out string title, out string details)
        {
            title = permission.Text("title") ?? "";
            details = permission.Text("description") ?? "";
            if (permission.Text("sessionId") != session || string.IsNullOrWhiteSpace(title) ||
                title.Length > 256 || details.Length > 4000 ||
                permission.Field("options") is not { ValueKind: JsonValueKind.Array } options ||
                options.GetArrayLength() is < 2 or > 20) return false;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var allows = 0;
            var rejects = 0;
            foreach (var option in options.EnumerateArray())
            {
                if (option.Text("optionId") is not { Length: > 0 and <= 128 } id || !ids.Add(id)) return false;
                if (option.Text("kind") == "allow_once") allows++;
                if (option.Text("kind") == "reject_once") rejects++;
            }
            // Don't present controls when either once-only decision is ambiguous or unavailable.
            if (allows != 1 || rejects != 1) return false;

            var subject = permission.Field("subject");
            var tool = subject.Field("toolCall");
            if (subject.Text("type") == "tool_call" && tool.Text("toolCallId") is { Length: > 0 } &&
                !string.IsNullOrWhiteSpace(details))
                return true;
            if (subject.Text("type") != "command" || subject.Text("command") is not { Length: > 0 and <= 2048 } command ||
                subject.Text("cwd") is not { Length: > 0 and <= 2048 } cwd || !Path.IsPathFullyQualified(cwd))
                return false;
            details = string.Join("\n", new[] { details, command, cwd }.Where(text => text.Length > 0));
            return true;
        }
    }

    private static async Task<JsonElement> SetPreviewSelectAsync(ProviderLineReader output, StreamWriter writer,
        int requestId, string sessionId, string configId, string value, CancellationToken ct,
        PreviewCompactCatalog? compactCatalog = null)
    {
        await SendAsync(writer, WrapRequest(requestId, BuildPreviewSelectBody(sessionId, configId, value)), ct);
        return ValidatePreviewConfigResult(await ReadPreviewResultAsync(output, writer, requestId, null, null, ct,
            compactCatalog: compactCatalog), sessionId);
    }

    internal static string BuildPreviewSelectBody(string sessionId, string configId, string value) =>
        "\"jsonrpc\":\"2.0\",\"method\":\"session/set_config_option\",\"params\":{\"sessionId\":" + Quote(sessionId) +
        ",\"configId\":" + Quote(configId) + ",\"type\":\"id\",\"value\":" + Quote(value) + "}";

    internal static JsonElement ValidatePreviewConfigResult(JsonElement updated, string sessionId) =>
        // The schema keys this result by JSON-RPC request ID rather than sessionId.
        // If a provider includes a session ID anyway, contradictory identity is not a receipt.
        updated.Field("sessionId").ValueKind == JsonValueKind.Undefined || updated.Text("sessionId") == sessionId
            ? updated : default;

    internal static JsonElement ReadPreviewModelOption(JsonElement session) =>
        ReadPreviewSelectOption(session, static item => item.Text("category") == "model");

    internal static JsonElement ReadPreviewEffortOption(JsonElement session) =>
        ReadPreviewSelectOption(session, static item => item.Text("category") == "thought_level" ||
            item.Text("category") == "thinking" && item.Text("type") == "select");

    private static JsonElement ReadPreviewSelectOption(JsonElement session, Func<JsonElement, bool> matchesCategory)
    {
        if (session.Field("configOptions") is not { ValueKind: JsonValueKind.Array } configuration ||
            configuration.GetArrayLength() > 256)
            return default;
        var matches = configuration.EnumerateArray().Where(matchesCategory).Take(2).ToArray();
        if (matches.Length != 1) return default;
        var option = matches[0];
        if (option.Text("type") != "select" || option.Text("configId") is not { Length: > 0 and <= 128 } configId ||
            !IsOpaque(configId) || configuration.EnumerateArray().Count(item => item.Text("configId") == configId) != 1 ||
            option.Text("currentValue") is not { Length: > 0 and <= 256 } current ||
            option.Field("options") is not { ValueKind: JsonValueKind.Array } choices ||
            choices.GetArrayLength() is < 1 or > 256)
            return default;

        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in EnumerateConfigChoices(option))
        {
            if (values.Count >= 256 || item.Text("value") is not { Length: > 0 and <= 256 } value || !IsOpaque(value) ||
                item.Text("name") is not { Length: > 0 and <= 256 } || !values.Add(value))
                return default;
        }
        return values.Contains(current) ? option : default;

        static bool IsOpaque(string value) => value == value.Trim() && !value.Any(char.IsControl);
    }

    private static bool HasRpcError(JsonElement frame) =>
        frame.Field("error").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

    private static bool ValidPreviewSessionLists(JsonElement session) =>
        (session.Field("configOptions").ValueKind is JsonValueKind.Undefined or JsonValueKind.Array) &&
        (session.Field("availableCommands").ValueKind is JsonValueKind.Undefined or JsonValueKind.Array);

    // The provider stream carries keyed text updates. Replacement and clearing must not
    // be mistaken for append; reasoning remains buffered for the activity timeline.
    internal sealed class PreviewMessages
    {
        private readonly Dictionary<(ProviderStreamEventKind Kind, string Id), StringBuilder> _messages = [];
        private readonly AcpPreviewCompactionProjection _compaction = new();
        internal AcpPreviewTerminalProjection Terminals { get; } = new();
        private int _characters;
        private string? _checklistId;

        internal bool Apply(JsonElement update, out ProviderStreamEvent? textEvent)
        {
            textEvent = null;
            var type = update.Text("sessionUpdate");
            if (type == "compaction_update")
            {
                textEvent = _compaction.Observe(update);
                return true;
            }
            if (type is "plan_update" or "plan_removed")
            {
                textEvent = ProjectChecklist(type, update);
                return true;
            }
            var kind = type switch
            {
                "agent_message_chunk" or "agent_message" => ProviderStreamEventKind.TextDelta,
                "agent_thought_chunk" or "agent_thought" => ProviderStreamEventKind.ReasoningDelta,
                _ => (ProviderStreamEventKind?)null
            };
            if (kind is null || update.Text("messageId") is not { Length: > 0 and <= 512 } id) return true;
            var content = update.Field("content");
            var replace = type is "agent_message" or "agent_thought";
            if (replace ? content.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array) :
                content.ValueKind != JsonValueKind.Object) return true;
            var key = (kind.Value, id);
            if (!_messages.TryGetValue(key, out var message))
            {
                if (_messages.Count >= 1024) return false;
                _messages[key] = message = new();
            }
            if (replace)
            {
                _characters -= message.Length;
                message.Clear();
                if (content.ValueKind == JsonValueKind.Array)
                    foreach (var block in content.EnumerateArray())
                        if (!Append(ReadText(block))) return false;
                if (kind == ProviderStreamEventKind.TextDelta)
                    textEvent = new(kind.Value, message.ToString(), MessageId: id, ReplacesMessage: true);
                return true;
            }
            var text = ReadText(content);
            if (!Append(text)) return false;
            if (kind == ProviderStreamEventKind.TextDelta && text.Length > 0)
                textEvent = new(kind.Value, text, MessageId: id);
            return true;

            bool Append(string text)
            {
                if (text.Length > 2_000_000 - _characters) return false;
                _characters += text.Length;
                message.Append(text);
                return true;
            }

            string ReadText(JsonElement block)
            {
                if (block.Text("type") == "text") return block.Text("text") ?? "";
                if (kind != ProviderStreamEventKind.TextDelta) return "";
                // Render only fixed descriptive labels. Never copy payloads,
                // URIs or arbitrary MIME strings into the transcript.
                return block.Text("type") switch
                {
                    "image" when block.Text("mimeType") == "image/png" => "[ACP image (image/png)]",
                    "image" when block.Text("mimeType") == "image/jpeg" => "[ACP image (image/jpeg)]",
                    "image" => "[ACP image]",
                    "audio" when block.Text("mimeType") == "audio/wav" => "[ACP audio (audio/wav)]",
                    "audio" => "[ACP audio]",
                    "resource" when block.Field("resource").Field("blob").ValueKind == JsonValueKind.String =>
                        "[ACP binary resource]",
                    _ => "",
                };
            }
        }

        private ProviderStreamEvent? ProjectChecklist(string type, JsonElement update)
        {
            // The native timeline has one passive checklist slot. Ignore a
            // removal for a different ACP plan, including an older checklist.
            if (type == "plan_removed")
            {
                if (_checklistId is not { } current || BoundedText(update, "planId", 256) != current) return null;
                _checklistId = null;
                return Checklist(current, []);
            }

            var plan = update.Field("plan");
            if (BoundedText(plan, "type", 8) != "items" || BoundedText(plan, "planId", 256) is not { } id ||
                string.IsNullOrWhiteSpace(id) || plan.Field("entries") is not { ValueKind: JsonValueKind.Array } entries ||
                entries.GetArrayLength() > ProviderTurnPlanProjection.MaximumSteps) return null;
            var steps = ImmutableArray.CreateBuilder<ProviderPlanStep>(entries.GetArrayLength());
            var characters = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                if (BoundedText(entry, "content", ProviderTurnPlanProjection.MaximumStepCharacters) is not { } raw)
                    return null;
                var status = BoundedText(entry, "status", 20) switch
                {
                    "pending" => (ProviderPlanStepStatus?)ProviderPlanStepStatus.Pending,
                    "in_progress" => ProviderPlanStepStatus.InProgress,
                    "completed" => ProviderPlanStepStatus.Completed,
                    _ => null,
                };
                var text = raw.Trim();
                if (text.Length == 0) text = $"Step {steps.Count + 1}";
                characters += text.Length;
                if (status is null || characters > ProviderTurnPlanProjection.MaximumChecklistCharacters) return null;
                steps.Add(new(text, status.Value));
            }

            _checklistId = id;
            return Checklist(id, steps.MoveToImmutable());

            static ProviderStreamEvent Checklist(string id, ImmutableArray<ProviderPlanStep> steps) =>
                new(ProviderStreamEventKind.PlanUpdated, "", Plan: new(ProviderTurnPlanKind.TodoList, id, "", steps, ""));

            static string? BoundedText(JsonElement element, string name, int maximum)
            {
                var value = element.Field(name);
                return value.ValueKind == JsonValueKind.String && JsonMarshal.GetRawUtf8Value(value).Length <= maximum * 6 + 2 &&
                    value.GetString() is { } text && text.Length <= maximum ? text : null;
            }
        }

        internal IEnumerable<ProviderStreamEvent> ReasoningEvents() => _messages
            .Where(pair => pair.Key.Kind == ProviderStreamEventKind.ReasoningDelta && pair.Value.Length > 0)
            .Select(pair => new ProviderStreamEvent(pair.Key.Kind, pair.Value.ToString()));
    }

    private static ProviderStreamEvent PreviewError(string message) => new(ProviderStreamEventKind.Error, message);
}
