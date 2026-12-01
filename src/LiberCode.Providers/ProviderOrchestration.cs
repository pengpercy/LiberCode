using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed record ProviderOrchestrator(string Command, [property: System.Text.Json.Serialization.JsonPropertyName("args")] string[] Arguments)
{
    public string AsStdioJson() => "{\"command\":" + Encode(Command) + ",\"args\":[" +
        string.Join(',', Arguments.Select(Encode)) + "]}";

    internal static string Encode(string value) => JsonSerializer.Serialize(value, LiberCodeJsonContext.Default.String);
}

public sealed record ProviderSubagentUpdate(string Id, string? Title, string? Model, ThreadStatus Status, string? Detail, bool IsStart = false);

internal static class ProviderOrchestrationEvents
{
    internal static bool IsSessionId(string? value) => value is { Length: > 0 and <= 160 } &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') && char.IsAsciiLetterOrDigit(value[0]);

    internal static IReadOnlyList<ProviderStreamEvent> ParseClaude(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var frame = doc.RootElement;
            // The same parser can consume a recorded provider frame during replay.
            if (Field(frame, "frame") is { ValueKind: JsonValueKind.Object } envelope) frame = envelope;
            if (Text(frame, "type") != "system") return [];
            var subtype = Text(frame, "subtype");
            if (subtype == "init" && Text(frame, "session_id") is { } session && IsSessionId(session))
                return [new(ProviderStreamEventKind.SessionIdentity, session)];
            if (subtype is not ("task_started" or "task_progress" or "task_notification" or "task_updated") || Text(frame, "task_id") is not { } id)
                return [];
            var status = Status(Text(frame, "status"));
            var description = Text(frame, "description");
            return [Agent(id, subtype == "task_started" ? description : null, Text(frame, "model"), status,
                Text(frame, "summary") ?? (subtype != "task_started" ? description : null), subtype == "task_started")];
        }
        catch (JsonException) { return []; }
    }

    internal static IReadOnlyList<ProviderStreamEvent> ParseCodex(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var frame = doc.RootElement;
            // The same parser can consume a recorded provider frame during replay.
            if (Field(frame, "frame") is { ValueKind: JsonValueKind.Object } envelope) frame = envelope;
            if (Text(frame, "type") == "thread.started" && Text(frame, "thread_id") is { } session && IsSessionId(session))
                return [new(ProviderStreamEventKind.SessionIdentity, session)];
            var item = Field(frame, "item");
            if (item.ValueKind != JsonValueKind.Object) item = Field(Field(frame, "params"), "item");
            var type = Text(item, "type");
            if (type is "sub_agent_activity" or "subAgentActivity")
            {
                var id = Text(item, "agentThreadId", "agent_thread_id");
                if (id is null) return [];
                var path = Text(item, "agentPath", "agent_path");
                var kind = Text(item, "kind");
                return [Agent(id, path?.Split('/').LastOrDefault(), Text(item, "model"), Status(kind),
                    Text(item, "summary", "message"), kind == "started")];
            }
            if (type is not ("collab_tool_call" or "collabAgentToolCall" or "collab_agent_tool_call")) return [];
            var states = Field(item, "agents_states");
            if (states.ValueKind != JsonValueKind.Object) states = Field(item, "agentsStates");
            var tool = Text(item, "tool");
            var title = tool is "spawnAgent" or "spawn_agent" ? Text(item, "prompt")?.Split('\n', 2)[0] : null;
            var model = Text(item, "model");
            if (states.ValueKind == JsonValueKind.Object && states.EnumerateObject().Any())
                return states.EnumerateObject().Select(state => Agent(state.Name, title, model, Status(Text(state.Value, "status")), Text(state.Value, "message"))).ToArray();
            var receivers = Field(item, "receiver_thread_ids");
            if (receivers.ValueKind != JsonValueKind.Array) receivers = Field(item, "receiverThreadIds");
            if ((tool is "spawnAgent" or "spawn_agent") && receivers.ValueKind == JsonValueKind.Array)
                return receivers.EnumerateArray().Where(id => id.ValueKind == JsonValueKind.String)
                    .Select(id => Agent(id.GetString()!, title, model, ThreadStatus.Preparing, null)).ToArray();
            return [];
        }
        catch (JsonException) { return []; }
    }

    internal static bool IsClaudeChildFrame(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return Field(doc.RootElement, "parent_tool_use_id").ValueKind == JsonValueKind.String;
        }
        catch (JsonException) { return false; }
    }

    private static ProviderStreamEvent Agent(string id, string? title, string? model, ThreadStatus state, string? detail, bool isStart = false) =>
        new(ProviderStreamEventKind.Subagent, "", Subagent: new(id,
            title is { Length: > 100 } ? title[..100] : title, string.IsNullOrWhiteSpace(model) ? null : model, state, detail, isStart));

    private static ThreadStatus Status(string? state) => state switch
    {
        "pendingInit" or "pending_init" or "queued" => ThreadStatus.Preparing,
        "waiting" or "blocked" or "waiting_for_input" => ThreadStatus.Waiting,
        "completed" or "done" or "success" => ThreadStatus.Completed,
        "failed" or "errored" or "error" or "notFound" or "not_found" => ThreadStatus.Failed,
        "stopped" or "cancelled" or "shutdown" => ThreadStatus.Cancelled,
        "interrupted" => ThreadStatus.Interrupted,
        _ => ThreadStatus.Running
    };

    private static JsonElement Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;
    private static string? Text(JsonElement value, params string[] names) => names.Select(name => Field(value, name))
        .FirstOrDefault(field => field.ValueKind == JsonValueKind.String) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
}
