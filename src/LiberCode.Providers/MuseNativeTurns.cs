using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed record MuseMissingSessionRecovery(string SourceSessionId, string RenderedPrompt, string DisplayedPrompt, string CredentialProof)
{
    // This value contains local visible transcript text. Keep it out of diagnostics.
    public override string ToString() => nameof(MuseMissingSessionRecovery);
}

public sealed partial class ProviderSetup
{
    internal static async IAsyncEnumerable<ProviderStreamEvent> ExecuteMuseTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct, MuseTurnOwners owners)
    {
        var resumeId = string.IsNullOrEmpty(request.ResumeSessionId) ? null : request.ResumeSessionId;
        if (resumeId is null && request.RequireExactResume ||
            resumeId is not null && (!ProviderOrchestrationEvents.IsSessionId(resumeId) ||
                request.Launch is not { Remote: null } || string.IsNullOrEmpty(request.ConversationOwnerId)))
        {
            yield return new(ProviderStreamEventKind.Error, "无法确认原会话可续接，未发送消息，也未新建会话。");
            yield break;
        }
        var plan = request.InteractionMode == InteractionMode.Plan;
        var launch = PrepareMuseLaunch(request.Launch ?? new("muse", [], new Dictionary<string, string>()));
        if (launch.Arguments.Count > 0 || request.IsDelegated)
        {
            yield return new(ProviderStreamEventKind.Error, "Muse 需要标准启动参数，当前适配器无法执行委派会话。");
            yield break;
        }
        var intendedId = resumeId ?? Guid.CreateVersion7().ToString();
        using var owner = owners.TryAcquire(request.ConversationOwnerId, intendedId);
        if (owner is null)
        {
            yield return new(ProviderStreamEventKind.Error, "此 Muse 会话仍有一轮在执行，未发送新消息。");
            yield break;
        }
        yield return new(ProviderStreamEventKind.StartupPhase, resumeId is null ? "starting" : "resume");
        using var rpc = new RpcProcess(launch, plan ? ["serve", "--disable-shell", "--disable-write"] : ["serve"], ct, request.WorkingDirectory, discardError: true);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        startup.CancelAfter(TimeSpan.FromSeconds(40));
        var setup = startup.Token;
        var initialized = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"libercode\",\"title\":\"LiberCode\",\"version\":\"1\"},\"capabilities\":{\"requestedCapabilities\":[]}}", false, setup);
        if (Field(initialized, "result").ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Muse 未能建立审批协议连接。");
        await rpc.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\"}", setup);
        var approvalMode = plan ? "denyUnmatched" : "promptUnmatched";
        var model = request.Selection.ModelId is "" or "default" ? "" : ",\"modelId\":" + Quote(request.Selection.ModelId);
        string SessionParameters(string nativeId, bool resume) =>
            "\"commandId\":" + Quote(Guid.CreateVersion7().ToString()) +
            ",\"sessionId\":" + Quote(nativeId) + ",\"permissionProfile\":\":ask-me\"" +
            (resume ? ",\"excludeItems\":true" : ",\"workspaceRoot\":" + Quote(request.WorkingDirectory) +
                ",\"providerId\":\"meta\",\"approvalMode\":" + Quote(approvalMode) + model);
        var session = await rpc.RequestAsync(MuseCommand(resumeId is null ? "session/start" : "session/resume",
            SessionParameters(intendedId, resumeId is not null)), false, setup);
        var turnRequestId = 3;
        var recovering = false;
        if (resumeId is not null && request.RequireExactResume &&
            request.MuseRecovery is { RenderedPrompt.Length: > 0 } recovery && recovery.SourceSessionId == resumeId &&
            IsMuseSessionDefinitelyMissing(session) &&
            MuseExactCredentialProof(launch) is { } credential && credential == recovery.CredentialProof)
        {
            var account = await rpc.RequestAsync(MuseCommand("account/read", ""), false, setup);
            turnRequestId++;
            var accountState = Field(account, "result");
            var replacementId = Guid.CreateVersion7().ToString();
            if (Text(accountState, "state") == "apiKey" &&
                Field(accountState, "credentialRequired").ValueKind == JsonValueKind.True &&
                MuseExactCredentialProof(launch) == recovery.CredentialProof &&
                owner.TryReserveReplacement(replacementId))
            {
                yield return new(ProviderStreamEventKind.StartupPhase, "recover-context");
                // The failed resume is known to have sent no turn. Start once
                // on the same host and send only after it proves the new ID.
                session = await rpc.RequestAsync(MuseCommand("session/start",
                    SessionParameters(replacementId, resume: false)), false, setup);
                recovering = true;
                intendedId = replacementId;
                turnRequestId++;
            }
        }
        var bodyResult = Field(session, "result");
        var descriptor = Field(bodyResult, "session");
        var sessionId = Text(descriptor, "sessionId");
        if (sessionId != intendedId ||
            Text(Field(bodyResult, "history"), "noneReason") == "projectionUnavailable")
        {
            yield return new(ProviderStreamEventKind.Error, resumeId is null || recovering
                ? "Muse 未确认新会话，未发送消息。" : "无法确认原会话可续接，未发送消息，也未新建会话。");
            yield break;
        }
        if (Text(descriptor, "activeTurnId").Length > 0)
        {
            yield return new(ProviderStreamEventKind.Error, "此 Muse 会话仍有一轮在执行，未发送新消息。");
            yield break;
        }
        if (resumeId is not null && !recovering)
        {
            var requestParams = ",\"sessionId\":" + Quote(sessionId);
            var updated = await rpc.RequestAsync(MuseCommand("session/setApprovalMode", "\"commandId\":" +
                Quote(Guid.CreateVersion7().ToString()) + requestParams + ",\"mode\":" + Quote(approvalMode)), false, setup);
            if (Field(updated, "result").ValueKind == JsonValueKind.Undefined)
            {
                yield return new(ProviderStreamEventKind.Error, "Muse 无法恢复当前会话的权限设置，未发送消息。");
                yield break;
            }
            turnRequestId++;
            if (model.Length > 0 && Text(descriptor, "modelId") != request.Selection.ModelId)
            {
                updated = await rpc.RequestAsync(MuseCommand("session/setModel", "\"commandId\":" +
                    Quote(Guid.CreateVersion7().ToString()) + requestParams + ",\"model\":{\"modelId\":" +
                    Quote(request.Selection.ModelId) + ",\"providerId\":\"meta\"}"), false, setup);
                if (Field(updated, "result").ValueKind == JsonValueKind.Undefined)
                {
                    yield return new(ProviderStreamEventKind.Error, "Muse 无法切换原会话的模型，未发送消息。");
                    yield break;
                }
                turnRequestId++;
            }
        }
        if (recovering && MuseExactCredentialProof(launch) != request.MuseRecovery!.CredentialProof)
        {
            yield return new(ProviderStreamEventKind.Error, "提供方凭据在准备期间已更改，未发送消息。请重试。");
            yield break;
        }
        if (SupportsMuseNativeContinuation(launch))
            yield return new(recovering ? ProviderStreamEventKind.MuseSessionRecovered : ProviderStreamEventKind.SessionIdentity, sessionId);
        var turnId = Guid.CreateVersion7().ToString();
        await using var output = rpc.ReadTurnOutput(ct, (line, approvals) =>
        {
            if (!line.Contains("approval/resolved", StringComparison.Ordinal) && !line.Contains("turn/completed", StringComparison.Ordinal)) return;
            var frame = Json(line);
            var body = Field(frame, "params");
            if (Text(body, "sessionId") != sessionId) return;
            if (Text(frame, "method") == "approval/resolved" && Text(body, "approvalId") is { Length: > 0 } resolved)
                approvals.Cancel(resolved);
            if (Text(frame, "method") == "turn/completed" && Text(body, "turnId") == turnId) approvals.Close();
        });
        if (!plan) yield return new(ProviderStreamEventKind.PermissionNotice, "Muse 使用原生询问规则，计划模式会禁用命令与写入。");
        if (recovering && MuseExactCredentialProof(launch) != request.MuseRecovery!.CredentialProof)
        {
            yield return new(ProviderStreamEventKind.Error, "提供方凭据在准备期间已更改，未发送消息。请重试。");
            yield break;
        }
        var prompt = ProviderAttachmentInput.WithFilePaths(
            recovering ? request.MuseRecovery!.RenderedPrompt : request.Prompt, request.Attachments ?? []);
        var effectiveModel = model.Length == 0 ? Text(descriptor, "modelId") : request.Selection.ModelId;
        var matchingModel = launch.MuseModelCatalog.FirstOrDefault(candidate =>
            candidate.Driver == ProviderDriverKind.Muse && candidate.Id == effectiveModel);
        var resolvedEffort = ResolveMuseReasoningEffort(matchingModel, request.Selection.Effort);
        var effort = resolvedEffort is null ? "" : ",\"reasoningEffort\":" + Quote(resolvedEffort);
        var roots = resumeId is null ? "" : ",\"workspaceRoots\":[" +
            string.Join(',', (request.AdditionalWorkingDirectories ?? []).Prepend(request.WorkingDirectory)
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .Select(path => Quote(MuseWorkspaceRoot(path)))) + "]";
        await rpc.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + turnRequestId + ",\"method\":\"turn/start\",\"params\":{\"commandId\":" + Quote(turnId) +
            ",\"sessionId\":" + Quote(sessionId) + ",\"input\":[{\"type\":\"text\",\"text\":" + Quote(prompt) + "}]" + effort + roots +
            (recovering ? ",\"displayText\":" + Quote(request.MuseRecovery!.DisplayedPrompt) : "") + "}}", setup);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var nextRequestId = turnRequestId;
        var accepted = false;
        JsonElement lastSubscriptionUsage = default;
        var earlyFrames = new Queue<JsonElement>();
        var earlyCharacters = 0;
        while (true)
        {
            JsonElement frame;
            var characters = 0;
            if (accepted && earlyFrames.TryDequeue(out var early))
                frame = early;
            else
            {
                var line = await output.ReadAsync(accepted ? ct : setup);
                if (line is null) break;
                characters = line.Length;
                frame = Json(line);
            }
            if (ProviderWire.IsResponse(frame, turnRequestId))
            {
                if (accepted || Text(Field(frame, "result"), "turnId") != turnId)
                {
                    output.Approvals.Close();
                    yield return new(ProviderStreamEventKind.Error, "Muse 未确认本轮消息，未自动重发。");
                    yield break;
                }
                accepted = true;
                startup.CancelAfter(Timeout.InfiniteTimeSpan);
                yield return new(ProviderStreamEventKind.StartupPhase, "ready");
                continue;
            }
            if (Field(frame, "id") is { ValueKind: JsonValueKind.Number } response && response.TryGetInt32(out var responseId) &&
                responseId > turnRequestId && responseId <= nextRequestId && ProviderWire.IsResponse(frame, responseId) && Field(frame, "error").ValueKind != JsonValueKind.Undefined)
            {
                yield return new(ProviderStreamEventKind.Error, "Muse 拒绝了审批回包。" + Text(Field(frame, "error"), "message"));
                yield break;
            }
            if (ProviderWire.RpcId(frame) is { } serverId && Text(frame, "method").Length > 0)
            {
                await rpc.SendAsync(ProviderWire.RpcUnsupported(serverId), ct);
                continue;
            }
            var body = Field(frame, "params");
            var method = Text(frame, "method");
            // Muse reports subscription windows without a session ID on this provider process.
            if (method == "usage/changed")
            {
                if (ReadMuseNumber(body, "observedAtMs") is { } updateTime && updateTime > 0 &&
                    (ReadMuseNumber(lastSubscriptionUsage, "observedAtMs") is not { } previous || updateTime >= previous))
                    lastSubscriptionUsage = body;
                continue;
            }
            if (Text(body, "sessionId") != sessionId) continue;
            // MSP notifications may race the acknowledgement. Preserve their
            // order, but never surface output or authorize tools before the
            // host ties the result to this exact turn.
            if (!accepted)
            {
                earlyCharacters += characters;
                if (earlyFrames.Count >= 128 || earlyCharacters > 1_048_576)
                {
                    output.Approvals.Close();
                    yield return new(ProviderStreamEventKind.Error, "Muse 未确认本轮消息，未自动重发。");
                    yield break;
                }
                earlyFrames.Enqueue(frame);
                continue;
            }
            switch (method)
            {
                case "approval/requested" when Text(body, "turnId") == turnId && Text(body, "approvalId") is { Length: > 0 } approvalId:
                {
                    var requirement = Field(body, "currentRequirementId");
                    if (Text(requirement, "approvalId") != approvalId) break;
                    var choices = MuseApprovalChoices(body);
                    var approval = output.Approvals.Begin(approvalId, Text(body, "toolName") is { Length: > 0 } tool ? tool : Text(Field(body, "subject"), "kind"),
                        Text(body, "rawArgs") is { Length: > 0 } inputs ? inputs : ProviderWire.Describe(Field(body, "subject")));
                    if (approval is null) break;
                    if (plan || choices.Allow is null || (choices.Deny ?? choices.Cancel) is null) approval.Cancel();
                    else yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                    var decision = await approval.WaitAsync();
                    var choice = choices.Resolve(decision, plan);
                    if (output.Approvals.CanReply(approvalId))
                    {
                        if (choice is null) throw new InvalidOperationException("Muse 未提供一次性拒绝或取消选项，已停止会话。");
                        var reply = "{\"jsonrpc\":\"2.0\",\"id\":" + ++nextRequestId + ",\"method\":\"approval/decide\",\"params\":{\"commandId\":" + Quote(Guid.CreateVersion7().ToString()) +
                            ",\"sessionId\":" + Quote(sessionId) + ",\"approvalId\":" + Quote(approvalId) + ",\"requirementId\":" + requirement.GetRawText() +
                            ",\"choiceId\":" + Quote(choice) + "}}";
                        await ProviderWire.SendApprovalReplyOnceAsync(token => rpc.SendAsync(reply, token), output.Disconnected, ct);
                    }
                    yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);
                    break;
                }
                case "item/completed":
                    var item = Field(body, "item");
                    if (Text(item, "turnId") != turnId || Text(item, "itemId") is not { Length: > 0 } itemId ||
                        !seen.Add(itemId)) break;
                    if (Text(item, "kind") == "agentMessage")
                        yield return new(ProviderStreamEventKind.TextDelta, Text(item, "text"), StartsMessage: true);
                    else if (PresentMuseItem(item, itemId) is { } activity)
                        yield return activity;
                    break;
                case "turn/completed" when Text(body, "turnId") == turnId:
                    yield return MuseTerminalOutcome(body, lastSubscriptionUsage, DateTimeOffset.UtcNow);
                    yield break;
                case "userInput/requested" when Text(body, "turnId") == turnId:
                    throw new InvalidOperationException("Muse 请求了当前客户端无法处理的输入，会话已停止。");
            }
        }
        yield return new(ProviderStreamEventKind.Error, "Muse 在轮次完成前断开。");
    }

    private static bool IsMuseSessionDefinitelyMissing(JsonElement response)
    {
        var failure = Field(response, "error");
        return Field(response, "result").ValueKind == JsonValueKind.Undefined &&
            Field(failure, "code") is { ValueKind: JsonValueKind.Number } code &&
            code.TryGetInt32(out var errorCode) && errorCode == -32020 &&
            Text(Field(failure, "data"), "kind") == "sessionNotFound";
    }

    private static string MuseCommand(string method, string parameters) =>
        "\"jsonrpc\":\"2.0\",\"method\":" + Quote(method) + ",\"params\":{" + parameters + "}";

    private static string MuseWorkspaceRoot(string path)
    {
        if (!OperatingSystem.IsWindows()) return path;
        path = path.Replace('/', '\\');
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    private static readonly Regex MuseNamedReset = new(
        @"\bresets at (\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MuseStatus429 = new(
        @"\b429\b", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static ProviderStreamEvent MuseTerminalOutcome(JsonElement body, JsonElement subscriptionUsage, DateTimeOffset now)
    {
        var terminal = Text(body, "terminal");
        if (terminal == "completed") return new(ProviderStreamEventKind.Completed, "");

        var error = Field(body, "error");
        var detail = Text(error, "message") is { Length: > 0 } message ? message : Text(body, "reason");
        var display = detail.Length > 4096 ? detail[..4096] : detail;
        var quota = ReadMuseNumber(Field(error, "quota"), "resetsAtMs");
        // Only turn completion is terminal; cancellation and retry notices cannot start recovery.
        var limited = terminal.Length > 0 && terminal is not ("cancelled" or "interrupted") &&
            (quota is not null ||
                MuseStatus429.IsMatch(display) &&
                (display.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                 display.Contains("usage limit", StringComparison.OrdinalIgnoreCase)));
        if (!limited) return new(ProviderStreamEventKind.Error, display);

        var future = new List<DateTimeOffset>(4);
        void AddMillis(double? millis)
        {
            if (millis is not (> 0 and <= 253402300799999)) return;
            var value = DateTimeOffset.FromUnixTimeMilliseconds((long)millis.Value);
            if (value > now) future.Add(value);
        }

        AddMillis(quota);
        foreach (var name in new[] { "window", "weekly" })
        {
            var window = Field(subscriptionUsage, name);
            if (ReadMuseNumber(window, "usedPercent") is >= 100)
                AddMillis(ReadMuseNumber(window, "resetsAtMs"));
        }
        if (detail.Length <= 4096)
        {
            var match = MuseNamedReset.Match(display);
            if (match.Success &&
                DateTimeOffset.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) &&
                value > now)
                future.Add(value.ToUniversalTime());
        }

        return new(ProviderStreamEventKind.Error, display,
            UsageLimit: new ProviderUsageLimit(future.Count > 0 ? future.Max() : null));
    }

    private static double? ReadMuseNumber(JsonElement obj, string key) =>
        Field(obj, key) is { ValueKind: JsonValueKind.Number } value &&
        value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    internal static MuseApprovalOptionSet MuseApprovalChoices(JsonElement body) => new(
        MuseChoice(body, "approved"), MuseChoice(body, "denied"), MuseChoice(body, "abort"));

    internal sealed record MuseApprovalOptionSet(string? Allow, string? Deny, string? Cancel)
    {
        internal string? Resolve(ProviderApprovalDecision decision, bool plan = false) => decision switch
        {
            ProviderApprovalDecision.AllowOnce => Allow,
            ProviderApprovalDecision.Deny => Deny ?? Cancel,
            // Plans should reject a tool without ending the entire read-only turn when possible.
            ProviderApprovalDecision.Cancelled when plan => Deny ?? Cancel,
            _ => Cancel ?? Deny
        };
    }

    private static string? MuseChoice(JsonElement body, string decision) => Field(body, "availableChoices") is { ValueKind: JsonValueKind.Array } choices
        ? choices.EnumerateArray().Where(choice => Text(choice, "decision") == decision && Text(choice, "scope") == "once")
            .Select(choice => Text(choice, "choiceId")).FirstOrDefault(id => id.Length > 0) : null;
}
