using System.Runtime.CompilerServices;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private static async Task<int?> ObservePiExitAfterEofAsync(RpcProcess rpc, CancellationToken ct)
    {
        // EOF can arrive just before the OS reports child exit. Do not hang
        // the turn when a live process closes only its output pipe.
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(TimeSpan.FromMilliseconds(250));
        try { await rpc.WaitForExitAsync(wait.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return rpc.ObservedExitCode;
    }

    internal static async IAsyncEnumerable<ProviderStreamEvent> ExecutePiTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (request.IsDelegated || request.InteractionMode == InteractionMode.Plan || request.RuntimeMode != RuntimeMode.FullAccess)
        {
            yield return new(ProviderStreamEventKind.Error, "Pi 仅能在完全访问的普通会话中运行，只有扩展发出的确认请求可在会话内审批。");
            yield break;
        }
        var isCompact = TryParsePiCompact(request.Prompt, out var instructions) || request.Command == "compact";
        if (isCompact && (request.Command != "compact" || request.ResumeSessionId is null ||
            request.Attachments is { Count: > 0 } || request.TrailingCommandText is { Length: > 0 }))
        {
            yield return new(ProviderStreamEventKind.Error, PiCompactUnavailable);
            yield break;
        }
        if (isCompact && request.CommandArguments is { } commandArguments) instructions = commandArguments.Trim();
        if (isCompact && instructions is { Length: > 16000 })
        {
            yield return new(ProviderStreamEventKind.Error, PiCompactInstructionsTooLong);
            yield break;
        }
        var managed = request.PiSessionScope is not null || request.ResumeSessionId is not null || request.RequireExactResume;
        var route = managed ? await PiSessionRoute.OpenAsync(request, ct) : null;
        if (managed && route is null)
        {
            yield return new(ProviderStreamEventKind.Error, isCompact ? PiCompactUnavailable : PiNativeSessionUnavailable);
            yield break;
        }
        using var lease = route?.Acquire();
        if (route is not null && lease is null)
        {
            yield return new(ProviderStreamEventKind.Error, "原 Pi 会话正在使用，未发送消息。");
            yield break;
        }
        var launch = request.Launch ?? new("pi", [], new Dictionary<string, string>());
        if (NormalizePiArguments(launch.Arguments, out _) is not { } launchArgs)
        {
            yield return new(ProviderStreamEventKind.Error, PiInvalidArgumentsDetail);
            yield break;
        }
        if (PiTurnArguments(launchArgs, request.Selection, route) is not { } args)
        {
            yield return new(ProviderStreamEventKind.Error, PiSelectionFailed);
            yield break;
        }
        using var rpc = new RpcProcess(launch with { Arguments = [] }, args, ct, request.WorkingDirectory, discardError: true);
        if (await ConfirmPiTurnSelectionAsync(rpc, request.Selection, ct) is { } startupError)
        {
            yield return new(ProviderStreamEventKind.Error, startupError);
            yield break;
        }
        (string Id, string File)? opening = null;
        if (route is not null)
        {
            var state = await ReadPiNativeStateAsync(rpc, ct);
            opening = route.ReadStateTarget(state);
            var actual = route.NativeId is null ? null : await route.ReadStateIdentityAsync(state, ct);
            if (route.NativeId is null)
            {
                // A fresh turn also has to prove a new owned destination
                // before the user's prompt leaves the app.
                if (opening is not { } target || !PiHasMessageCount(state, 0) ||
                    File.Exists(target.File) || new FileInfo(target.File).LinkTarget is not null)
                {
                    yield return new(ProviderStreamEventKind.Error, PiNativeSessionUnavailable);
                    yield break;
                }
            }
            else
            {
                if (!route.MatchesRequested(actual) || isCompact && !PiCanCompactState(state))
                {
                    yield return new(ProviderStreamEventKind.Error, isCompact ? PiCompactUnavailable : PiNativeSessionUnavailable);
                    yield break;
                }
                yield return new(ProviderStreamEventKind.SessionIdentity, actual!.Value.Id);
            }
        }
        if (isCompact)
        {
            await foreach (var item in ExecutePiCompactAsync(rpc, route!, instructions, ct)) yield return item;
            yield break;
        }
        var composedPrompt = request.ExpandPiSkillReferences && request.Launch is { Remote: null } admitted &&
            Path.IsPathFullyQualified(admitted.Executable) && request.Command is null && request.TrailingCommandText is null
                ? await ExpandPiLocalSkillsAsync(rpc, request.Prompt, ct) : request.Prompt;
        NativeSteerTurnIdentity? activeIdentity = route?.NativeId is { } storedId && request.NativeSteerRunId is { } runId &&
            runId != Guid.Empty && request.RegisterNativeSteer is not null && request.PiSessionScope is not null
            ? new(runId, storedId, runId.ToString("N")) : null;
        var activeCompact = activeIdentity is { } identity ? new PiActiveCompact(rpc, identity, ct) : null;
        // Only the exact locally managed process may extend its turn when
        // the native provider explicitly confirms a retry. Nothing is resent.
        var retryScope = route is not null && launch.Remote is null;
        var observedRetry = new PiOwnedRetry(retryScope, activeCompact is not null);
        var consumedRetry = new PiOwnedRetry(retryScope, activeCompact is not null);
        await using var output = rpc.ReadTurnOutput(ct, (line, approvals) =>
        {
            // For the managed retry scope, always decode the frame: JSON
            // escapes can spell any event key/name without a raw substring.
            if (!retryScope && !line.Contains("agent_end", StringComparison.Ordinal) &&
                !line.Contains("agent_settled", StringComparison.Ordinal) &&
                (activeCompact is null || !line.Contains("response", StringComparison.Ordinal) &&
                    !line.Contains("extension_ui_request", StringComparison.Ordinal))) return;
            var observed = Json(line);
            activeCompact?.Observe(observed);
            var retry = observedRetry.Observe(observed);
            if (retry is PiOwnedRetry.Decision.Reject or PiOwnedRetry.Decision.FailedPending or PiOwnedRetry.Decision.TerminalFailure ||
                (retry != PiOwnedRetry.Decision.Intermediate &&
                 Text(observed, "type") is ("agent_end" or "agent_settled") && activeCompact?.Current is null))
                approvals.Close();
        });
        var files = request.Attachments ?? [];
        var images = new List<string>();
        foreach (var image in files.Where(file => file.IsImage))
        {
            var bytes = await File.ReadAllBytesAsync(image.FilePath, ct);
            images.Add(PiImagePresentation(bytes, image.MimeType));
        }
        var prompt = ProviderAttachmentInput.WithFilePaths(composedPrompt, files.Where(file => !file.IsImage));
        yield return new(ProviderStreamEventKind.PermissionNotice, "Pi 会显示扩展发出的确认请求。其他操作由 Pi 的原生规则管理。");
        await SendFrameAsync("{\"id\":\"prompt\",\"type\":\"prompt\",\"message\":" + Quote(prompt) + ",\"images\":[" + string.Join(',', images) + "]}", ct);
        NativeSteerLease? registered = null;
        try
        {
            var verifiedAfterCompact = false;
            DateTimeOffset? retryStartedAt = null;
            while (await output.ReadAsync(ct) is { } line)
            {
                var frame = Json(line);
                switch (consumedRetry.Observe(frame))
                {
                    case PiOwnedRetry.Decision.Intermediate:
                    case PiOwnedRetry.Decision.Recovered:
                    case PiOwnedRetry.Decision.FailedPending:
                        continue;
                    case PiOwnedRetry.Decision.Started:
                        retryStartedAt ??= DateTimeOffset.UtcNow;
                        yield return new(ProviderStreamEventKind.ProviderRetryUpdated, "",
                            ProviderRetry: new(consumedRetry.Attempt, consumedRetry.Maximum, "", retryStartedAt.Value));
                        continue;
                    case PiOwnedRetry.Decision.Reject:
                    case PiOwnedRetry.Decision.TerminalFailure:
                        yield return new(ProviderStreamEventKind.Error, "Pi 原生重试未成功确认。未重新发送消息。");
                        yield break;
                }
                switch (Text(frame, "type"))
                {
                    case "extension_ui_request" when Text(frame, "id") is { Length: > 0 } approvalId:
                    {
                        var method = Text(frame, "method");
                        if (method is not ("confirm" or "select" or "input" or "editor")) break;
                        var approval = output.Approvals.Begin(approvalId, Text(frame, "title"), Text(frame, "message"));
                        if (approval is null) break;
                        if (method == "confirm") yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                        else approval.Cancel();
                        var decision = await approval.WaitAsync();
                        var response = decision == ProviderApprovalDecision.Cancelled ? "\"cancelled\":true"
                            : decision == ProviderApprovalDecision.AllowOnce ? "\"confirmed\":true" : "\"confirmed\":false";
                        if (output.Approvals.CanReply(approvalId))
                            await ProviderWire.SendApprovalReplyOnceAsync(
                                token => SendFrameAsync("{\"type\":\"extension_ui_response\",\"id\":" + Quote(approvalId) + "," + response + "}", token),
                                output.Disconnected, ct);
                        activeCompact?.ApprovalHandled();
                        yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);
                        break;
                    }
                    case "message_update":
                        var delta = Field(frame, "assistantMessageEvent");
                        if (Text(delta, "type") == "text_delta") yield return new(ProviderStreamEventKind.TextDelta, Text(delta, "delta"));
                        if (Text(delta, "type") == "thinking_delta") yield return new(ProviderStreamEventKind.ReasoningDelta, Text(delta, "delta"));
                        break;
                    case "tool_execution_start":
                    case "tool_execution_end":
                        var name = Text(frame, "toolName");
                        yield return new(Text(frame, "type") == "tool_execution_start" ? ProviderStreamEventKind.ToolCallStarted : ProviderStreamEventKind.ToolCallCompleted,
                            name, name, ActivityId: Text(frame, "toolCallId"), ToolFailed: PiToolFailed(frame));
                        break;
                    case "response" when Text(frame, "command") == "prompt" &&
                        (activeCompact is null || Text(frame, "id") == "prompt") && Field(frame, "success").ValueKind == JsonValueKind.False:
                        yield return new(ProviderStreamEventKind.Error, Text(frame, "error"));
                        yield break;
                    case "response" when Text(frame, "command") == "prompt" && Text(frame, "id") == "prompt" &&
                        Field(frame, "success").ValueKind == JsonValueKind.True && activeIdentity is { } ready &&
                        activeCompact is { Available: true } transport && registered is null:
                        registered = new(ready, new ComposerRunningTurn(request.Selection, request.RuntimeMode, request.InteractionMode),
                            true, transport.SendCompactAsync, retainCorrelatedReceiptOnTerminal: true);
                        request.RegisterNativeSteer!(new(ready, registered, request.PiSessionScope));
                        break;
                    case "response" when Text(frame, "command") == "get_state" && activeCompact?.Current is { Sent: false } admission &&
                        Text(frame, "id") == admission.AdmissionId:
                        var activeState = Field(frame, "success").ValueKind == JsonValueKind.True ? Field(frame, "data") : default;
                        var activeSession = await route!.ReadStateIdentityAsync(activeState, ct);
                        if (!route.MatchesRequested(activeSession) ||
                            Field(activeState, "isStreaming").ValueKind != JsonValueKind.True ||
                            Field(activeState, "isCompacting").ValueKind != JsonValueKind.False ||
                            !await activeCompact.SendVerifiedCompactAsync(admission, ct))
                        {
                            activeCompact.Finish(admission, false);
                            if (activeCompact.SawTerminal) goto FinishTurn;
                        }
                        break;
                    case "compaction_start" when activeCompact?.Current is { Sent: true, Started: false } starting:
                        starting.Started = true;
                        yield return new(ProviderStreamEventKind.ToolCallStarted, "正在压缩上下文", ActivityId: starting.Id);
                        break;
                    case "response" when Text(frame, "command") == "compact" && activeCompact?.Current is { Sent: true, CheckingState: false } compact &&
                        Text(frame, "id") == compact.Id:
                        if (!HasPiCompactResult(frame))
                        {
                            activeCompact.Finish(compact, Field(frame, "success").ValueKind == JsonValueKind.False ? false : null);
                            yield return new(ProviderStreamEventKind.ToolCallCompleted, "上下文压缩失败", ActivityId: compact.Id, ToolFailed: true);
                            if (activeCompact.SawTerminal) goto FinishTurn;
                            break;
                        }
                        compact.CheckingState = true;
                        await SendFrameAsync("{\"id\":" + Quote(compact.ProbeId) + ",\"type\":\"get_state\"}", ct);
                        break;
                    case "response" when Text(frame, "command") == "get_state" && activeCompact?.Current is { CheckingState: true } verifying &&
                        Text(frame, "id") == verifying.ProbeId:
                        var state = Field(frame, "success").ValueKind == JsonValueKind.True ? Field(frame, "data") : default;
                        var actual = await route!.ReadStateIdentityAsync(state, ct);
                        if (!route.MatchesRequested(actual))
                        {
                            activeCompact.Finish(verifying, null);
                            yield return new(ProviderStreamEventKind.Error, PiNativeSessionUnavailable);
                            yield break;
                        }
                        verifiedAfterCompact = Field(state, "isStreaming").ValueKind == JsonValueKind.False &&
                            Field(state, "isCompacting").ValueKind == JsonValueKind.False;
                        if (verifiedAfterCompact)
                        {
                            activeCompact.CloseAdmission();
                            registered?.Retire();
                        }
                        activeCompact.Finish(verifying, true);
                        yield return new(ProviderStreamEventKind.ToolCallCompleted, "上下文已压缩", ActivityId: verifying.Id);
                        if (verifiedAfterCompact) goto FinishTurn;
                        break;
                    case "agent_end":
                    case "agent_settled":
                        // Native compact aborts the inference first. Its old
                        // terminal event is not a receipt and must not kill this process.
                        if (activeCompact?.Current is not null) break;
                        goto FinishTurn;
                }
            }
            ct.ThrowIfCancellationRequested();
            var observedExit = launch.Remote is null ? await ObservePiExitAfterEofAsync(rpc, ct) : null;
            ct.ThrowIfCancellationRequested();
            yield return new(ProviderStreamEventKind.Error, observedExit is { } code && code != 0
                ? $"Pi RPC 在轮次完成前退出（退出码 {code}）。"
                : "Pi RPC 在轮次完成前断开。");
            yield break;

            FinishTurn:
            activeCompact?.CloseAdmission();
            registered?.Retire();
            if (route is not null && !verifiedAfterCompact)
            {
                // Pi may only write the file after its first assistant message.
                var state = await ReadPiNativeStateAsync(rpc, output, ct,
                    consumedRetry.HasObservedRetry ? consumedRetry.AllowsTerminalProbeFrame : null);
                if (consumedRetry.HasObservedRetry &&
                    (Field(state, "isStreaming").ValueKind != JsonValueKind.False ||
                     Field(state, "isCompacting").ValueKind != JsonValueKind.False))
                {
                    yield return new(ProviderStreamEventKind.Error, "Pi 原生重试未成功确认。未重新发送消息。");
                    yield break;
                }
                var actual = await route.ReadStateIdentityAsync(state, ct);
                if (actual is { } settled && actual == opening)
                {
                    if (route.NativeId is null) yield return new(ProviderStreamEventKind.SessionIdentity, settled.Id);
                }
                else if (route.NativeId is not null || consumedRetry.HasObservedRetry)
                {
                    yield return new(ProviderStreamEventKind.Error, PiNativeSessionUnavailable);
                    yield break;
                }
            }
            yield return new(ProviderStreamEventKind.Completed, "");
        }
        finally
        {
            activeCompact?.Retire();
            if (registered is not null)
            {
                registered.Retire();
                request.RegisterNativeSteer!(null);
            }
        }

        Task SendFrameAsync(string frame, CancellationToken token) => activeCompact is null
            ? rpc.SendAsync(frame, token) : activeCompact.SendFrameAsync(frame, token);
    }
}
