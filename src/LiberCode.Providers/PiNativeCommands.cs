using System.Runtime.CompilerServices;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string PiCompactUnavailable = "Pi 压缩上下文需要已确认且空闲的原会话；未发送消息。";
    private const string PiCompactInstructionsTooLong = "Pi 压缩指令过长，未压缩上下文。";
    private const string PiNativeSessionUnavailable = "无法确认原 Pi 会话，未发送新消息或新建替代会话。";

    // T3 parsePiCompactCommand: exact lowercase command and whitespace boundary.
    public static bool TryParsePiCompact(string text, out string? instructions)
    {
        instructions = null;
        var trimmed = text.AsSpan().Trim();
        const string command = "/compact";
        if (!trimmed.StartsWith(command, StringComparison.Ordinal) ||
            trimmed.Length > command.Length && !char.IsWhiteSpace(trimmed[command.Length]))
            return false;
        var suffix = trimmed[command.Length..].Trim();
        if (!suffix.IsEmpty) instructions = suffix.ToString();
        return true;
    }

    // An instance with a known native conversation cannot turn a settings
    // or workspace edit into consent to replay that conversation elsewhere.
    public static bool HasPiScopeDrift(IReadOnlyList<ChatTurnRecord> history, ModelSelection selection, string? scope)
    {
        if (selection.Driver != ProviderDriverKind.Pi) return false;
        var known = history.LastOrDefault(turn =>
            turn.Execution is { Started: true, NativeSessionConfirmed: true } previous &&
            previous.Selection.Driver == ProviderDriverKind.Pi && previous.Selection.InstanceId == selection.InstanceId &&
            !string.IsNullOrWhiteSpace(previous.SessionScope) && Guid.TryParseExact(previous.SessionId, "D", out _));
        return known?.Execution is { } native && native.SessionScope != scope;
    }

    private static bool PiCanCompactState(JsonElement state) =>
        Field(state, "isStreaming").ValueKind == JsonValueKind.False &&
        Field(state, "isCompacting").ValueKind == JsonValueKind.False &&
        PiMessageCount(state) is > 0;

    private static bool PiHasMessageCount(JsonElement state, int expected) => PiMessageCount(state) == expected;

    private static int? PiMessageCount(JsonElement state) =>
        Field(state, "messageCount") is { ValueKind: JsonValueKind.Number } count && count.TryGetInt32(out var messages)
            ? messages : null;

    private static async Task<JsonElement> ReadPiNativeStateAsync(RpcProcess rpc, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try { return await RequestPiSelectionAsync(rpc, "get_state", deadline.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return default; }
        catch (Exception error) when (IsPiProbeFailure(error)) { return default; }
    }

    private static async Task<JsonElement> ReadPiNativeStateAsync(RpcProcess rpc, ProviderLineReader output, CancellationToken ct,
        Func<JsonElement, bool>? acceptFrame = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var id = Guid.NewGuid().ToString("N");
        try
        {
            await rpc.SendAsync("{\"id\":" + Quote(id) + ",\"type\":\"get_state\"}", deadline.Token);
            while (await output.ReadAsync(deadline.Token) is { } line)
            {
                var frame = Json(line);
                if (acceptFrame is not null && !acceptFrame(frame)) return default;
                if (Text(frame, "id") != id || Text(frame, "type") != "response" || Text(frame, "command") != "get_state") continue;
                return Field(frame, "success").ValueKind == JsonValueKind.True ? Field(frame, "data") : default;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception error) when (IsPiProbeFailure(error)) { }
        return default;
    }

    private static bool HasPiCompactResult(JsonElement frame)
    {
        var data = Field(frame, "data");
        return Field(frame, "success").ValueKind == JsonValueKind.True &&
            Field(data, "summary").ValueKind == JsonValueKind.String &&
            Text(data, "firstKeptEntryId") is { Length: > 0 };
    }

    private static async IAsyncEnumerable<ProviderStreamEvent> ExecutePiCompactAsync(RpcProcess rpc, PiSessionRoute route,
        string? instructions, [EnumeratorCancellation] CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N");
        const string tool = "正在压缩上下文";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        await using var output = rpc.ReadTurnOutput(deadline.Token);
        var submitted = false;
        var settled = false;
        try
        {
            var fields = string.IsNullOrWhiteSpace(instructions) ? "" : ",\"customInstructions\":" + Quote(instructions);
            await rpc.SendAsync("{\"id\":" + Quote(id) + ",\"type\":\"compact\"" + fields + "}", deadline.Token);
            submitted = true;
            yield return new(ProviderStreamEventKind.ToolCallStarted, tool, ActivityId: id);
            while (await ReadCompactLineAsync() is { } line)
            {
                var frame = Json(line);
                if (Text(frame, "id") != id || Text(frame, "type") != "response" || Text(frame, "command") != "compact") continue;
                settled = true;
                var ok = HasPiCompactResult(frame);
                if (ok)
                {
                    var state = await ReadPiNativeStateAsync(rpc, output, deadline.Token);
                    ok = route.MatchesRequested(await route.ReadStateIdentityAsync(state, deadline.Token));
                }
                var title = ok ? "上下文已压缩" : "上下文压缩失败";
                yield return new(ProviderStreamEventKind.ToolCallCompleted, title, ActivityId: id, ToolFailed: !ok);
                yield return ok
                    ? new(ProviderStreamEventKind.Completed, "")
                    : new(ProviderStreamEventKind.Error, "Pi 未确认压缩上下文。未重新发送。");
                yield break;
            }
            yield return new(ProviderStreamEventKind.Error, "Pi 未确认压缩上下文。未重新发送。");
        }
        finally
        {
            if (submitted && !settled)
            {
                // Best-effort native stop, then the caller disposes the
                // subprocess. Ambiguous delivery is never retried.
                using var abort = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                try { await rpc.SendAsync("{\"type\":\"abort\"}", abort.Token); }
                catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException) { }
            }
        }

        async Task<string?> ReadCompactLineAsync()
        {
            try { return await output.ReadAsync(deadline.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        }
    }
}
