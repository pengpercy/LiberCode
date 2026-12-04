using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed partial class AcpClientDriver
{
    private async IAsyncEnumerable<ProviderStreamEvent> ExecutePreviewTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (Kind != ProviderDriverKind.AcpRegistry || request.Launch?.Remote is not null ||
            request.InteractionMode == InteractionMode.Plan || request.RuntimeMode != RuntimeMode.FullAccess ||
            request.IsDelegated || request.Orchestrator is not null || request.AdditionalWorkingDirectories?.Count > 0 ||
            request.Attachments?.Count > 0 || request.Command is not null || request.Prompt.TrimStart().StartsWith('/') ||
            string.IsNullOrWhiteSpace(request.Prompt) || !Path.IsPathFullyQualified(request.WorkingDirectory) ||
            !string.IsNullOrEmpty(request.Selection.Effort) || !string.IsNullOrEmpty(request.Selection.ServiceTier) ||
            request.Selection.Thinking is not null || request.Selection.Ultracode is not null ||
            !string.IsNullOrEmpty(request.Selection.ContextWindow))
        {
            yield return PreviewError("ACP v2 预览仅支持本地 ACP Registry 的全权限普通文本轮次，不支持附带设置或委派。未发送消息。");
            yield break;
        }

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

        using var process = StartPreviewProcess(psi);
        if (process is null)
        {
            yield return PreviewError("无法启动 ACP v2 智能体。");
            yield break;
        }

        // Drain stderr without persisting tokens or private paths.
        using var drainLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, drainLifetime.Token);
        var frames = new ProviderStartupFrameReader(process.StandardOutput, maximumCharacters: 256 * 1024);
        await using var output = new ProviderLineReader(frames.ReadStartupLineAsync, ct);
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

            var resumeId = request.ResumeSessionId;
            var resuming = !string.IsNullOrWhiteSpace(resumeId);
            if (resuming && initialized.Field("capabilities").Field("session").ValueKind != JsonValueKind.Object)
            {
                yield return PreviewError("智能体未声明 v2 会话续接能力。未重发旧消息，也未开启新会话。");
                yield break;
            }

            string? synchronizedState = null;
            var body = resuming
                ? "\"jsonrpc\":\"2.0\",\"method\":\"session/resume\",\"params\":{\"sessionId\":" + Quote(resumeId!) +
                    ",\"cwd\":" + Quote(request.WorkingDirectory) + ",\"mcpServers\":[]}"
                : BuildSessionNewBody(request.WorkingDirectory, AcpInitializeContract.V2);
            await SendAsync(writer, WrapRequest(2, body), setup.Token);
            var session = await ReadPreviewResultAsync(output, writer, 2, resumeId,
                state => synchronizedState = state, setup.Token);
            if (resuming)
            {
                if (synchronizedState != "idle" ||
                    session.ValueKind != JsonValueKind.Object ||
                    !ValidPreviewSessionLists(session) ||
                    session.Field("sessionId").ValueKind != JsonValueKind.Undefined && session.Text("sessionId") != resumeId)
                {
                    yield return PreviewError("ACP v2 未确认原会话空闲可用。未重发旧消息，也未开启新会话。");
                    yield break;
                }
                sessionId = resumeId;
            }
            else if (!IsValidSessionSetup(session, AcpInitializeContract.V2))
            {
                yield return PreviewError("ACP v2 未返回有效会话。未发送消息。");
                yield break;
            }
            else sessionId = session.Text("sessionId");

            var model = request.Selection.ModelId;
            if (model != "default" && !(session.Field("configOptions") is { ValueKind: JsonValueKind.Array } options &&
                    options.EnumerateArray().Any(option => option.Text("category") == "model" &&
                        option.Text("type") == "select" && option.Text("currentValue") == model)))
            {
                yield return PreviewError("ACP v2 预览未确认已选择该模型，不会自动切换或发送消息。");
                yield break;
            }

            if (initialized.Field("capabilities").Field("session").ValueKind == JsonValueKind.Object)
                yield return new(ProviderStreamEventKind.SessionIdentity, sessionId!);

            yield return new(ProviderStreamEventKind.PermissionNotice, "ACP v2 预览拒绝所有交由客户端的授权请求。智能体原生权限由其自身配置决定。");
            var key = Guid.NewGuid().ToString("D");
            var prompt = "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"session/prompt\",\"params\":{\"sessionId\":" +
                Quote(sessionId!) + ",\"idempotencyKey\":" + Quote(key) + ",\"prompt\":[{\"type\":\"text\",\"text\":" +
                Quote(request.Prompt) + "}]}}";
            submitted = true; // On an interrupted write, receipt is still ambiguous; never resend.
            await SendAsync(writer, prompt, ct);

            bool accepted = false, active = false;
            string? stopReason = null;
            var messages = new PreviewMessages();
            while (await output.ReadAsync(ct) is { } line)
            {
                var frame = Parse(line);
                if (await AnswerPreviewRequestAsync(writer, frame, ct)) continue;
                if (frame.IsResponse(3))
                {
                    if (HasRpcError(frame) || string.IsNullOrWhiteSpace(frame.Field("result").Text("messageId")))
                    {
                        yield return PreviewError("ACP v2 未确认接收消息，不会自动重发。");
                        yield break;
                    }
                    accepted = true;
                }
                else if (frame.Text("method") == "session/update" && frame.Field("params").Text("sessionId") == sessionId)
                {
                    var update = frame.Field("params").Field("update");
                    if (update.Text("sessionUpdate") == "state_update")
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
                    else if (!messages.Apply(update))
                    {
                        yield return PreviewError("ACP v2 返回的消息过大，预览未继续读取。");
                        yield break;
                    }
                }
                if (accepted && stopReason is not null)
                {
                    completed = true;
                    foreach (var message in messages.Events()) yield return message;
                    yield return stopReason is "end_turn" or "max_tokens" or "max_turn_requests" or "refusal"
                        ? new(ProviderStreamEventKind.Completed, "")
                        : PreviewError(stopReason == "cancelled" ? "ACP v2 已取消本轮。" : "ACP v2 未正常完成本轮。");
                    yield break;
                }
            }
            ct.ThrowIfCancellationRequested();
            yield return PreviewError("ACP v2 连接中断，消息可能已送达；不会自动重发。");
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

    private static async Task<ProviderStreamEvent?> MovePreviewAsync(IAsyncEnumerator<ProviderStreamEvent> preview, CancellationToken ct)
    {
        try { return await preview.MoveNextAsync() ? preview.Current : null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return PreviewError("ACP v2 握手超时，未发送消息。");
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

    private static async Task<JsonElement> ReadPreviewResultAsync(ProviderLineReader output, StreamWriter writer, int id,
        string? synchronizedSession, Action<string?>? state, CancellationToken ct)
    {
        while (await output.ReadAsync(ct) is { } line)
        {
            var frame = Parse(line);
            if (await AnswerPreviewRequestAsync(writer, frame, ct)) continue;
            if (frame.IsResponse(id)) return HasRpcError(frame) ? default : frame.Field("result");
            if (state is not null && frame.Text("method") == "session/update" &&
                frame.Field("params").Text("sessionId") == synchronizedSession &&
                frame.Field("params").Field("update") is var update && update.Text("sessionUpdate") == "state_update")
                state(update.Text("state"));
        }
        return default;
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

    private static bool HasRpcError(JsonElement frame) =>
        frame.Field("error").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

    private static bool ValidPreviewSessionLists(JsonElement session) =>
        (session.Field("configOptions").ValueKind is JsonValueKind.Undefined or JsonValueKind.Array) &&
        (session.Field("availableCommands").ValueKind is JsonValueKind.Undefined or JsonValueKind.Array);

    // The desktop stream only appends text. Buffer v2 replacements by message ID instead
    // of duplicating snapshot text or applying a replacement as if it were a delta.
    private sealed class PreviewMessages
    {
        private readonly Dictionary<(ProviderStreamEventKind Kind, string Id), StringBuilder> _messages = [];
        private int _characters;

        internal bool Apply(JsonElement update)
        {
            var type = update.Text("sessionUpdate");
            var kind = type switch
            {
                "agent_message_chunk" or "agent_message" => ProviderStreamEventKind.TextDelta,
                "agent_thought_chunk" or "agent_thought" => ProviderStreamEventKind.ReasoningDelta,
                _ => (ProviderStreamEventKind?)null
            };
            if (kind is null || update.Text("messageId") is not { Length: > 0 } id) return true;
            var content = update.Field("content");
            if (content.ValueKind == JsonValueKind.Undefined) return true;
            var key = (kind.Value, id);
            if (!_messages.TryGetValue(key, out var message))
            {
                if (_messages.Count >= 1024) return false;
                _messages[key] = message = new();
            }
            if (type is "agent_message" or "agent_thought")
            {
                _characters -= message.Length;
                message.Clear();
                if (content.ValueKind != JsonValueKind.Array) return true;
                foreach (var block in content.EnumerateArray())
                    if (!Append(block)) return false;
                return true;
            }
            return Append(content);

            bool Append(JsonElement block)
            {
                if (block.Text("type") != "text" || block.Text("text") is not { } text) return true;
                if (text.Length > 2_000_000 - _characters) return false;
                _characters += text.Length;
                message.Append(text);
                return true;
            }
        }

        internal IEnumerable<ProviderStreamEvent> Events() => _messages
            .Where(pair => pair.Value.Length > 0)
            .Select(pair => new ProviderStreamEvent(pair.Key.Kind, pair.Value.ToString(),
                StartsMessage: pair.Key.Kind == ProviderStreamEventKind.TextDelta));
    }

    private static ProviderStreamEvent PreviewError(string message) => new(ProviderStreamEventKind.Error, message);
}
