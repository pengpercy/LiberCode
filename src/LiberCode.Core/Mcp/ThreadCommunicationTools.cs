using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Mcp;

public sealed record ThreadCommunicationTools(
    Func<CancellationToken, Task<IReadOnlyList<ThreadRecord>>> List,
    Func<ThreadSendRequest, CancellationToken, Task<ThreadDelivery>> Send,
    ThreadMailbox Mailbox);

public sealed partial class OrchestratorMcpServer
{
    private async Task<string> DispatchThreadToolAsync(string name, JsonElement args, CancellationToken ct)
    {
        var tools = communication ?? throw new InvalidOperationException("This host has no conversation transport.");
        if (Text(args, "environmentId") is { Length: > 0 })
            throw new InvalidOperationException("This host supports local threads.");
        if (name == "t3_thread_send")
        {
            var targetId = RequireThreadId(args);
            var message = Text(args, "message");
            if (string.IsNullOrWhiteSpace(message) || message.Length > 100_000)
                throw new ArgumentException("message must contain 1 to 100000 characters.");
            var mode = Text(args, "mode") ?? "auto";
            if (mode is not ("auto" or "queue" or "steer" or "restart"))
                throw new ArgumentException("Invalid message delivery mode.");
            if (Field(args, "outputSchema") is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
                throw new ArgumentException("Structured output is unavailable for this transport.");
            var receipt = Text(args, "clientRequestId");
            if (receipt?.Length > 200 || receipt is not null && string.IsNullOrWhiteSpace(receipt))
                throw new ArgumentException("clientRequestId must contain 1 to 200 characters.");
            var delivery = await tools.Send(new(targetId, message.Trim(), mode, IsTrue(args, "freshContext"), receipt), ct);
            return Json(json =>
            {
                json.WriteString("threadId", delivery.ThreadId);
                json.WriteString("messageId", delivery.MessageId);
                json.WriteString("runId", delivery.RunId);
                json.WriteString("status", StatusLabel(delivery.Status));
                json.WriteString("delivery", delivery.Delivery);
            });
        }

        var threads = await tools.List(ct);
        if (name == "t3_thread_list")
        {
            var project = IsTrue(args, "allProjects") ? null : Text(args, "projectId") ?? scope.Parent.ProjectId;
            var title = Text(args, "titleContains") ?? "";
            var statuses = Field(args, "statuses");
            var candidates = threads
                .Where(thread => project is null || thread.ProjectId == project)
                .Where(thread => thread.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
                .Where(thread => statuses.ValueKind != JsonValueKind.Array || statuses.GetArrayLength() == 0 ||
                    statuses.EnumerateArray().Any(status => status.ValueKind == JsonValueKind.String && status.GetString() == StatusLabel(thread.Status)))
                .Where(thread => Field(args, "settled").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    thread.IsSettled == IsTrue(args, "settled"))
                .Where(thread => Field(args, "includeSubagents").ValueKind != JsonValueKind.False ||
                    delegations.FindByChild(thread.ThreadId) is null)
                .ToArray();
            var cursor = ReadInt(args, "cursor", 0, 0, int.MaxValue);
            var limit = ReadInt(args, "limit", 40, 1, 100);
            var page = candidates.Skip(cursor).Take(limit).ToArray();
            return Json(json =>
            {
                json.WriteString("projectId", project);
                json.WriteString("currentThreadId", scope.Parent.ThreadId);
                json.WriteNumber("total", candidates.Length);
                if ((long)cursor + page.Length < candidates.Length) json.WriteNumber("nextCursor", cursor + page.Length);
                else json.WriteNull("nextCursor");
                json.WriteStartArray("threads");
                foreach (var thread in page) WriteThread(json, thread, tools.Mailbox.Latest(thread.ThreadId));
                json.WriteEndArray();
            });
        }

        var id = RequireThreadId(args);
        var target = threads.FirstOrDefault(thread => thread.ThreadId == id)
            ?? throw new KeyNotFoundException("Thread not found.");
        if (name == "t3_thread_read") return ReadThread(args, target, tools.Mailbox.Latest(id));

        if (IsTrue(args, "untilOutput") || IsTrue(args, "untilDelegatedWorkSettled"))
            throw new ArgumentException("This transport waits for the named message run.");
        var runId = Text(args, "runId") ?? tools.Mailbox.Latest(id)?.RunId;
        if (runId is null)
            return Json(json =>
            {
                json.WriteString("threadId", id);
                json.WriteNull("runId");
                json.WriteString("status", StatusLabel(target.Status));
                json.WriteBoolean("timedOut", false);
            });
        if (id == scope.Parent.ThreadId && tools.Mailbox.Get(runId)?.IsActive == true)
            throw new InvalidOperationException("A thread cannot wait for a message to itself while the current run holds its queue.");
        var timeout = TimeSpan.FromMilliseconds(ReadInt(args, "timeoutMs", 15000, 1, 45000));
        var waited = await tools.Mailbox.WaitAsync(id, runId, timeout, ct);
        var reply = engine.GetThread(id)?.Turns.LastOrDefault(turn => turn.Execution?.DeliveryRunId == runId)?.AssistantMarkdown;
        return Json(json =>
        {
            json.WriteString("threadId", id);
            json.WriteString("runId", runId);
            json.WriteString("status", StatusLabel(waited.Delivery.Status));
            json.WriteBoolean("timedOut", waited.TimedOut);
            if (reply is { Length: > 0 }) json.WriteString("reply", Clip(reply, 12000));
        });
    }

    private string ReadThread(JsonElement args, ThreadRecord thread, ThreadDelivery? latest)
    {
        var items = thread.Turns.SelectMany((turn, i) =>
        {
            var delivery = turn.Execution?.DeliveryRunId;
            var userId = delivery is null ? turn.TurnId + ":user" : "message:" + delivery["delivery:".Length..];
            var assistantId = (delivery ?? turn.TurnId) + ":assistant";
            return new[]
            {
                new ThreadTextItem(2 * i, userId, "user_message", turn.UserMessage, turn.Execution?.SenderThreadId),
                new ThreadTextItem(2 * i + 1, assistantId, "assistant_message", turn.AssistantMarkdown, null)
            };
        }).ToArray();
        var itemId = Text(args, "itemId");
        var cursor = ReadInt(args, "afterPosition", -1, -1, int.MaxValue);
        var limit = ReadInt(args, "limit", 20, 1, 100);
        var maxChars = ReadInt(args, "maxCharsPerItem", 2500, 1, 12000);
        var offset = ReadInt(args, "textOffset", 0, 0, int.MaxValue);
        var page = itemId is not null ? items.Where(item => item.Id == itemId).ToArray()
            : Field(args, "afterPosition").ValueKind == JsonValueKind.Number
                ? items.Where(item => item.Position > cursor).Take(limit).ToArray()
                : items.TakeLast(limit).ToArray();
        return Json(json =>
        {
            json.WritePropertyName("thread");
            WriteThread(json, thread, latest);
            json.WriteStartArray("items");
            foreach (var item in page)
            {
                json.WriteStartObject();
                json.WriteNumber("position", item.Position);
                json.WriteString("itemId", item.Id);
                json.WriteString("type", item.Role);
                if (item.Sender is { } sender) json.WriteString("senderThreadId", sender);
                var begin = itemId is null ? 0 : Math.Min(offset, item.Text.Length);
                if (SplitsSurrogatePair(item.Text, begin)) begin--;
                var end = begin + Math.Min(item.Text.Length - begin, maxChars);
                if (SplitsSurrogatePair(item.Text, end))
                    end = end - begin > 1 ? end - 1 : end + 1;
                json.WriteString("text", item.Text.AsSpan(begin, end - begin));
                var truncated = end < item.Text.Length;
                json.WriteBoolean("textTruncated", truncated);
                if (truncated) json.WriteNumber("nextTextOffset", end);
                else json.WriteNull("nextTextOffset");
                json.WriteEndObject();
            }
            json.WriteEndArray();
            if (page.Length > 0) json.WriteNumber("nextPosition", page[^1].Position);
            else json.WriteNull("nextPosition");
            json.WriteBoolean("hasMore", itemId is null && page.Length > 0 && page[^1].Position < items.Length - 1);
            if (itemId is null && page.Length > 0 && page[0].Position > 0)
                json.WriteNumber("earlierPosition", page[0].Position);
            else
                json.WriteNull("earlierPosition");
        });
    }

    private static bool SplitsSurrogatePair(string text, int index) =>
        index > 0 && index < text.Length &&
        char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]);

    private void WriteThread(Utf8JsonWriter json, ThreadRecord thread, ThreadDelivery? latest)
    {
        json.WriteStartObject();
        json.WriteString("threadId", thread.ThreadId);
        json.WriteString("projectId", thread.ProjectId);
        json.WriteString("title", thread.Title);
        json.WriteString("status", StatusLabel(thread.Status));
        json.WriteString("latestRunId", latest?.RunId);
        json.WriteString("providerInstanceId", thread.Selection.InstanceId);
        json.WriteString("model", thread.Selection.ModelId);
        json.WriteBoolean("settled", thread.IsSettled);
        json.WriteBoolean("pinned", thread.IsPinned);
        json.WriteString("parentThreadId", delegations.FindByChild(thread.ThreadId)?.ParentThreadId);
        json.WriteNumber("itemCount", thread.Turns.Count * 2);
        json.WriteEndObject();
    }

    private sealed record ThreadTextItem(int Position, string Id, string Role, string Text, string? Sender);
    private static string RequireThreadId(JsonElement args) => Text(args, "threadId") is { Length: > 0 } id
        ? id : throw new ArgumentException("threadId is required.");
    private static int ReadInt(JsonElement args, string key, int fallback, int min, int max) =>
        Field(args, key) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var parsed)
            ? Math.Clamp(parsed, min, max) : fallback;
    private static bool IsTrue(JsonElement args, string name) => Field(args, name).ValueKind == JsonValueKind.True;
    private static string StatusLabel(ThreadStatus status) => status == ThreadStatus.Preparing ? "starting" : status.ToString().ToLowerInvariant();
    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static string Json(Action<Utf8JsonWriter> content)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            content(json);
            json.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }
}
