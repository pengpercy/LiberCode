using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    internal static async IAsyncEnumerable<ProviderStreamEvent> ExecutePiTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (request.IsDelegated || request.InteractionMode == InteractionMode.Plan || request.RuntimeMode != RuntimeMode.FullAccess)
        {
            yield return new(ProviderStreamEventKind.Error, "Pi 仅能在完全访问的普通会话中运行，只有扩展发出的确认请求可在会话内审批。");
            yield break;
        }
        if (IsPiCompact(request.Command, request.Prompt))
        {
            yield return new(ProviderStreamEventKind.Error, PiCompactUnavailable);
            yield break;
        }
        var launch = request.Launch ?? new("pi", [], new Dictionary<string, string>());
        if (NormalizePiArguments(launch.Arguments, out _) is not { } launchArgs)
        {
            yield return new(ProviderStreamEventKind.Error, PiInvalidArgumentsDetail);
            yield break;
        }
        if (PiTurnArguments(launchArgs, request.Selection) is not { } args)
        {
            yield return new(ProviderStreamEventKind.Error, PiSelectionFailed);
            yield break;
        }
        using var rpc = new RpcProcess(launch with { Arguments = [] }, args, ct, request.WorkingDirectory);
        if (await ConfirmPiTurnSelectionAsync(rpc, request.Selection, ct) is { } startupError)
        {
            yield return new(ProviderStreamEventKind.Error, startupError);
            yield break;
        }
        await using var output = rpc.ReadTurnOutput(ct, (line, approvals) =>
        {
            if (line.Contains("agent_end", StringComparison.Ordinal) && Text(Json(line), "type") == "agent_end") approvals.Close();
        });
        var files = request.Attachments ?? [];
        var images = new List<string>();
        foreach (var image in files.Where(file => file.IsImage))
        {
            var bytes = await File.ReadAllBytesAsync(image.FilePath, ct);
            images.Add("{\"type\":\"image\",\"mimeType\":" + Quote(image.MimeType) + ",\"data\":" + Quote(Convert.ToBase64String(bytes)) + "}");
        }
        var prompt = ProviderAttachmentInput.WithFilePaths(request.Prompt, files.Where(file => !file.IsImage));
        yield return new(ProviderStreamEventKind.PermissionNotice, "Pi 会显示扩展发出的确认请求。其他操作由 Pi 的原生规则管理。");
        await rpc.SendAsync("{\"id\":\"prompt\",\"type\":\"prompt\",\"message\":" + Quote(prompt) + ",\"images\":[" + string.Join(',', images) + "]}", ct);
        while (await output.ReadAsync(ct) is { } line)
        {
            var frame = Json(line);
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
                            token => rpc.SendAsync("{\"type\":\"extension_ui_response\",\"id\":" + Quote(approvalId) + "," + response + "}", token),
                            output.Disconnected, ct);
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
                        name, name, ActivityId: Text(frame, "toolCallId"));
                    break;
                case "response" when Text(frame, "command") == "prompt" && Field(frame, "success").ValueKind == JsonValueKind.False:
                    yield return new(ProviderStreamEventKind.Error, Text(frame, "error"));
                    yield break;
                case "agent_end":
                    yield return new(ProviderStreamEventKind.Completed, "");
                    yield break;
            }
        }
        yield return new(ProviderStreamEventKind.Error, "Pi RPC 在轮次完成前断开。");
    }

    internal static async IAsyncEnumerable<ProviderStreamEvent> ExecuteMuseTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (request.RequireExactResume || !string.IsNullOrEmpty(request.ResumeSessionId))
        {
            // Catalog access says nothing about account/session ownership. Until MSP resume is
            // bound to a verified owner and identity, never replace an exact resume with a new session.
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
        using var rpc = new RpcProcess(launch, plan ? ["serve", "--disable-shell", "--disable-write"] : ["serve"], ct, request.WorkingDirectory);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        startup.CancelAfter(TimeSpan.FromSeconds(40));
        var setup = startup.Token;
        var initialized = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"libercode\",\"title\":\"LiberCode\",\"version\":\"1\"},\"capabilities\":{\"requestedCapabilities\":[]}}", false, setup);
        if (Field(initialized, "result").ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Muse 未能建立审批协议连接。");
        await rpc.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\"}", setup);
        var approvalMode = plan ? "denyUnmatched" : "promptUnmatched";
        var model = request.Selection.ModelId is "" or "default" ? "" : ",\"modelId\":" + Quote(request.Selection.ModelId);
        var session = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"session/start\",\"params\":{\"commandId\":" + Quote(Guid.NewGuid().ToString()) +
            ",\"workspaceRoot\":" + Quote(request.WorkingDirectory) + ",\"providerId\":\"meta\",\"approvalMode\":" + Quote(approvalMode) +
            ",\"permissionProfile\":\":ask-me\"" + model + "}", false, setup);
        var sessionId = Text(Field(Field(session, "result"), "session"), "sessionId");
        if (sessionId.Length == 0) throw new InvalidOperationException("Muse 未返回审批会话 ID。" + Text(Field(session, "error"), "message"));
        var turnId = Guid.NewGuid().ToString();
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
        var prompt = ProviderAttachmentInput.WithFilePaths(request.Prompt, request.Attachments ?? []);
        var effort = MuseEffortLabels.ContainsKey(request.Selection.Effort) ? ",\"reasoningEffort\":" + Quote(request.Selection.Effort) : "";
        await rpc.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"turn/start\",\"params\":{\"commandId\":" + Quote(turnId) +
            ",\"sessionId\":" + Quote(sessionId) + ",\"input\":[{\"type\":\"text\",\"text\":" + Quote(prompt) + "}]" + effort + "}}", setup);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var nextRequestId = 3;
        JsonElement lastSubscriptionUsage = default;
        while (await output.ReadAsync(ct) is { } line)
        {
            var frame = Json(line);
            if (ProviderWire.IsResponse(frame, 3) && Field(frame, "error").ValueKind != JsonValueKind.Undefined)
            {
                yield return new(ProviderStreamEventKind.Error, Text(Field(frame, "error"), "message"));
                yield break;
            }
            if (Field(frame, "id") is { ValueKind: JsonValueKind.Number } response && response.TryGetInt32(out var responseId) &&
                responseId >= 4 && ProviderWire.IsResponse(frame, responseId) && Field(frame, "error").ValueKind != JsonValueKind.Undefined)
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
            switch (method)
            {
                case "approval/requested" when Text(body, "turnId") == turnId && Text(body, "approvalId") is { Length: > 0 } approvalId:
                {
                    var requirement = Field(body, "currentRequirementId");
                    if (Text(requirement, "approvalId") != approvalId) break;
                    var allow = MuseChoice(body, "approved");
                    var deny = MuseChoice(body, "denied") ?? MuseChoice(body, "abort");
                    var approval = output.Approvals.Begin(approvalId, Text(body, "toolName") is { Length: > 0 } tool ? tool : Text(Field(body, "subject"), "kind"),
                        Text(body, "rawArgs") is { Length: > 0 } inputs ? inputs : ProviderWire.Describe(Field(body, "subject")));
                    if (approval is null) break;
                    if (plan || allow is null || deny is null) approval.Cancel();
                    else yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                    var decision = await approval.WaitAsync();
                    var choice = decision == ProviderApprovalDecision.AllowOnce ? allow : deny;
                    if (output.Approvals.CanReply(approvalId))
                    {
                        if (choice is null) throw new InvalidOperationException("Muse 未提供一次性拒绝或取消选项，已停止会话。");
                        var reply = "{\"jsonrpc\":\"2.0\",\"id\":" + ++nextRequestId + ",\"method\":\"approval/decide\",\"params\":{\"commandId\":" + Quote(Guid.NewGuid().ToString()) +
                            ",\"sessionId\":" + Quote(sessionId) + ",\"approvalId\":" + Quote(approvalId) + ",\"requirementId\":" + requirement.GetRawText() +
                            ",\"choiceId\":" + Quote(choice) + "}}";
                        await ProviderWire.SendApprovalReplyOnceAsync(token => rpc.SendAsync(reply, token), output.Disconnected, ct);
                    }
                    yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);
                    break;
                }
                case "item/completed":
                    var item = Field(body, "item");
                    if (Text(item, "turnId") != turnId || !seen.Add(Text(item, "itemId"))) break;
                    if (Text(item, "kind") == "agentMessage") yield return new(ProviderStreamEventKind.TextDelta, Text(item, "text"), StartsMessage: true);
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

    private static string? MuseChoice(JsonElement body, string decision) => Field(body, "availableChoices") is { ValueKind: JsonValueKind.Array } choices
        ? choices.EnumerateArray().Where(choice => Text(choice, "decision") == decision && Text(choice, "scope") == "once")
            .Select(choice => Text(choice, "choiceId")).FirstOrDefault(id => id.Length > 0) : null;
}
