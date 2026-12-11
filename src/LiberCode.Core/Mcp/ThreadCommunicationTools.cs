using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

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

        if (name == "t3_thread_list") ValidateThreadListArguments(args);
        var threads = await tools.List(ct);
        if (name == "t3_thread_list")
        {
            var project = IsTrue(args, "allProjects") ? null : Text(args, "projectId") ?? scope.Parent.ProjectId;
            var title = Text(args, "titleContains") ?? "";
            var statuses = Field(args, "statuses");
            var snoozed = Field(args, "snoozed");
            var filterSnoozes = snoozed.ValueKind is JsonValueKind.True or JsonValueKind.False;
            var activeSnoozes = filterSnoozes && engine is SqliteOrchestrationEngine sqlite
                ? sqlite.ReadActiveThreadSnoozes(DateTimeOffset.UtcNow) : null;
            bool IsSnoozed(ThreadRecord thread) => activeSnoozes?.Contains(thread.ThreadId) == true;
            var awaiting = delegations.ParentsAwaitingActiveLocalResults();
            ThreadStatus ProjectedStatus(ThreadRecord thread) =>
                thread.Status == ThreadStatus.Completed && awaiting.Contains(thread.ThreadId)
                    ? ThreadStatus.Waiting : thread.Status;
            var candidates = threads
                .Where(thread => project is null || thread.ProjectId == project)
                .Where(thread => thread.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
                .Where(thread => !filterSnoozes || IsSnoozed(thread) == snoozed.GetBoolean())
                .Where(thread => statuses.ValueKind != JsonValueKind.Array || statuses.GetArrayLength() == 0 ||
                    statuses.EnumerateArray().Any(status => status.ValueKind == JsonValueKind.String &&
                        MatchesThreadListStatus(ProjectedStatus(thread), status.GetString())))
                .Where(thread => Field(args, "settled").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    thread.IsSettled == IsTrue(args, "settled"))
                .Where(thread => Field(args, "includeSubagents").ValueKind != JsonValueKind.False ||
                    delegations.FindByChild(thread.ThreadId) is null)
                .ToArray();
            var cursor = ReadInt(args, "cursor", 0, 0, int.MaxValue);
            var limit = ReadInt(args, "limit", 40, 1, 100);
            var cap = ReadInt(args, "maxResponseBytes", 30_000, 4_096, 30_000);
            var room = cap - Encoding.UTF8.GetByteCount(ThreadPage([], int.MaxValue));
            if (room < 0) throw new ArgumentException("Thread list metadata is too large for a page.");

            var page = new List<string>(limit);
            foreach (var thread in candidates.Skip(cursor).Take(limit))
            {
                var delivery = tools.Mailbox.Latest(thread.ThreadId);
                var state = ProjectedStatus(thread);
                var isSnoozed = filterSnoozes ? (bool?)IsSnoozed(thread) : null;
                string Row(int limitForTitle)
                {
                    using var buffer = new MemoryStream();
                    using (var json = new Utf8JsonWriter(buffer))
                        WriteThread(json, thread, delivery, boundTitle: true, snoozed: isSnoozed,
                            projectedStatus: state, titleLimit: limitForTitle, includeOwnedTaskId: true);
                    return Encoding.UTF8.GetString(buffer.ToArray());
                }
                var row = Row(1_024);
                var bytes = Encoding.UTF8.GetByteCount(row) + (page.Count == 0 ? 0 : 1);
                if (bytes > room)
                {
                    if (page.Count != 0) break;
                    // Make progress even when Unicode escapes make the first bounded
                    // title too expensive. Only that first row can use a shorter prefix.
                    var lower = 0;
                    var upper = Math.Min(1_024, thread.Title.Length);
                    string? fitting = null;
                    while (lower <= upper)
                    {
                        var middle = lower + (upper - lower) / 2;
                        var trial = Row(middle);
                        if (Encoding.UTF8.GetByteCount(trial) <= room)
                        {
                            fitting = trial;
                            lower = middle + 1;
                        }
                        else upper = middle - 1;
                    }
                    row = fitting ?? throw new ArgumentException("A thread row cannot fit in the requested list page.");
                    bytes = Encoding.UTF8.GetByteCount(row);
                }
                page.Add(row);
                room -= bytes;
            }
            return ThreadPage(page, (long)cursor + page.Count < candidates.Length ? cursor + page.Count : null);

            string ThreadPage(IReadOnlyList<string> rows, int? next) => Json(json =>
            {
                json.WriteString("projectId", project);
                json.WriteString("currentThreadId", scope.Parent.ThreadId);
                json.WriteNumber("total", candidates.Length);
                if (next is { } continuation) json.WriteNumber("nextCursor", continuation);
                else json.WriteNull("nextCursor");
                json.WriteStartArray("threads");
                foreach (var row in rows) json.WriteRawValue(row, skipInputValidation: true);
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
        var itemCount = (int)Math.Min((long)thread.Turns.Count * 2, int.MaxValue);
        var itemId = Text(args, "itemId");
        var cursor = ReadInt(args, "afterPosition", -1, -1, int.MaxValue);
        var limit = ReadInt(args, "limit", 20, 1, 100);
        var maxChars = ReadInt(args, "maxCharsPerItem", 2500, 1, 12000);
        var offset = ReadInt(args, "textOffset", 0, 0, int.MaxValue);
        var hasBefore = Field(args, "beforePosition").ValueKind == JsonValueKind.Number;
        var before = ReadInt(args, "beforePosition", int.MaxValue, 0, int.MaxValue);
        var forward = !hasBefore && Field(args, "afterPosition").ValueKind == JsonValueKind.Number;
        var newest = itemId is null && !forward;
        var requested = SelectItems();

        IEnumerable<ThreadTextItem> SelectItems()
        {
            if (itemId is not null)
            {
                // Exact item retrieval keeps the existing order and IDs.
                for (var i = 0; i < thread.Turns.Count && i < (itemCount + 1L) / 2; i++)
                {
                    var turn = thread.Turns[i];
                    var position = 2 * i;
                    var delivery = turn.Execution?.DeliveryRunId;
                    var userId = delivery is null ? turn.TurnId + ":user" : "message:" + delivery["delivery:".Length..];
                    var assistantId = (delivery ?? turn.TurnId) + ":assistant";
                    if (userId == itemId)
                        yield return new(position, userId, "user_message", turn.UserMessage, turn.Execution?.SenderThreadId);
                    if (position + 1 < itemCount && assistantId == itemId)
                        yield return new(position + 1, assistantId, "assistant_message", turn.AssistantMarkdown, null);
                }
                yield break;
            }

            // A page needs only the requested slice, even for a long saved thread.
            var exclusiveEnd = Math.Min(before, itemCount);
            if (cursor >= exclusiveEnd - 1) yield break;
            if (forward)
            {
                for (var pos = cursor + 1; pos < exclusiveEnd && pos - cursor <= limit; pos++)
                    yield return ItemAt(pos);
            }
            else
            {
                for (var pos = exclusiveEnd - 1; pos > cursor && exclusiveEnd - pos <= limit; pos--)
                    yield return ItemAt(pos);
            }
        }

        ThreadTextItem ItemAt(int position)
        {
            var turn = thread.Turns[position / 2];
            var delivery = turn.Execution?.DeliveryRunId;
            if (position % 2 == 0)
            {
                var id = delivery is null ? turn.TurnId + ":user" : "message:" + delivery["delivery:".Length..];
                return new(position, id, "user_message", turn.UserMessage, turn.Execution?.SenderThreadId);
            }
            return new(position, (delivery ?? turn.TurnId) + ":assistant", "assistant_message", turn.AssistantMarkdown, null);
        }

        // Measure the serialized JSON, including escapes, not just characters in each message.
        const int maxResponseBytes = 30_000;
        const int pageEnvelopeReserve = 160;
        var header = Json(json =>
        {
            json.WritePropertyName("thread");
            WriteThread(json, thread, latest, boundTitle: true);
        });
        var remaining = maxResponseBytes - Encoding.UTF8.GetByteCount(header) - pageEnvelopeReserve;
        if (remaining <= 0)
            throw new ArgumentException("Thread metadata is too large for a page.");

        var page = new List<(int Position, string Json)>();
        foreach (var item in requested)
        {
            var begin = itemId is null ? 0 : Math.Min(offset, item.Text.Length);
            if (SplitsSurrogatePair(item.Text, begin)) begin--;
            var end = begin + Math.Min(item.Text.Length - begin, maxChars);
            if (SplitsSurrogatePair(item.Text, end))
                end = end - begin > 1 ? end - 1 : end + 1;
            var body = ThreadTextItemJson(item, begin, end);
            var length = Encoding.UTF8.GetByteCount(body);
            if (length + 1 > remaining)
            {
                if (page.Count != 0) break;
                // Empty end-of-item chunks are valid. With no text left,
                // an oversized item cannot be made smaller by text paging.
                var itemBudget = remaining - 1;
                if (begin >= end || itemBudget <= 0)
                    throw new ArgumentException("Thread item metadata is too large for a page.");
                body = FitThreadTextWithinBudget(item, begin, end, itemBudget)
                    ?? throw new ArgumentException("A complete character cannot fit in the thread page.");
                length = Encoding.UTF8.GetByteCount(body);
            }
            page.Add((item.Position, body));
            remaining -= length + 1;
        }
        if (newest) page.Reverse();

        return Json(json =>
        {
            json.WritePropertyName("thread");
            WriteThread(json, thread, latest, boundTitle: true);
            json.WriteStartArray("items");
            foreach (var item in page) json.WriteRawValue(item.Json, skipInputValidation: true);
            json.WriteEndArray();
            if (page.Count > 0) json.WriteNumber("nextPosition", page[^1].Position);
            else json.WriteNull("nextPosition");
            // No returned cursor means there is no next page to follow.
            json.WriteBoolean("hasMore", itemId is null && page.Count > 0 &&
                (hasBefore ? itemCount - 1 >= before : forward && page[^1].Position < itemCount - 1));
            if (itemId is null && page.Count > 0 && page[0].Position > 0)
                json.WriteNumber("earlierPosition", page[0].Position);
            else
                json.WriteNull("earlierPosition");
        });
    }

    private static string ThreadTextItemJson(ThreadTextItem item, int begin, int end) => Json(json =>
    {
        json.WriteNumber("position", item.Position);
        json.WriteString("itemId", item.Id);
        json.WriteString("type", item.Role);
        if (item.Sender is { } sender) json.WriteString("senderThreadId", sender);
        json.WriteString("text", item.Text.AsSpan(begin, end - begin));
        var truncated = end < item.Text.Length;
        json.WriteBoolean("textTruncated", truncated);
        if (truncated) json.WriteNumber("nextTextOffset", end);
        else json.WriteNull("nextTextOffset");
    });

    private static string? FitThreadTextWithinBudget(ThreadTextItem item, int begin, int end, int budget)
    {
        // Only called when the full candidate did not fit the first slot. Keep at least
        // one scalar so a returned nextTextOffset always advances.
        var low = begin + 1;
        var high = end;
        string? best = null;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var safeEnd = SplitsSurrogatePair(item.Text, middle) ? middle - 1 : middle;
            if (safeEnd <= begin)
            {
                low = middle + 1;
                continue;
            }
            var candidate = ThreadTextItemJson(item, begin, safeEnd);
            if (Encoding.UTF8.GetByteCount(candidate) <= budget)
            {
                best = candidate;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        return best;
    }

    private static bool SplitsSurrogatePair(string text, int index) =>
        index > 0 && index < text.Length &&
        char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]);

    private void WriteThread(Utf8JsonWriter json, ThreadRecord thread, ThreadDelivery? latest,
        bool boundTitle = false, bool? snoozed = null, ThreadStatus? projectedStatus = null, int titleLimit = 1_024,
        bool includeOwnedTaskId = false)
    {
        json.WriteStartObject();
        json.WriteString("threadId", thread.ThreadId);
        json.WriteString("projectId", thread.ProjectId);
        var title = thread.Title;
        if (boundTitle && title.Length > titleLimit)
            title = title[..(SplitsSurrogatePair(title, titleLimit) ? titleLimit - 1 : titleLimit)] + "…";
        json.WriteString("title", title);
        var status = projectedStatus ?? thread.Status;
        json.WriteString("status", StatusLabel(status));
        if (status != thread.Status) json.WriteString("threadStatus", StatusLabel(thread.Status));
        json.WriteString("latestRunId", latest?.RunId);
        json.WriteString("providerInstanceId", thread.Selection.InstanceId);
        json.WriteString("model", thread.Selection.ModelId);
        json.WriteBoolean("settled", thread.IsSettled);
        json.WriteBoolean("pinned", thread.IsPinned);
        if (snoozed is { } isSnoozed) json.WriteBoolean("snoozed", isSnoozed);
        var task = delegations.FindByChild(thread.ThreadId);
        json.WriteString("parentThreadId", task?.ParentThreadId);
        // A visible conversation is not necessarily an owned task. Only
        // expose the lookup receipt for the requesting thread's live child.
        if (includeOwnedTaskId && task is { IsActive: true } && task.ParentThreadId == scope.Parent.ThreadId)
            json.WriteString("taskId", task.TaskId);
        json.WriteNumber("itemCount", thread.Turns.Count * 2L);
        json.WriteEndObject();
    }

    private static bool MatchesThreadListStatus(ThreadStatus status, string? expected) =>
        expected == StatusLabel(status) || (status == ThreadStatus.Preparing && expected == "preparing");

    private static void ValidateThreadListArguments(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Undefined) return;
        if (args.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Thread list arguments must be an object.");
        foreach (var field in new[] { "allProjects", "snoozed", "settled", "includeSubagents" })
            if (Field(args, field).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False))
                throw new ArgumentException($"{field} must be a boolean.");
        foreach (var field in new[] { "projectId", "titleContains" })
            if (Field(args, field).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String))
                throw new ArgumentException($"{field} must be a string.");
        foreach (var field in new[] { "cursor", "limit", "maxResponseBytes" })
            if (Field(args, field) is { ValueKind: not JsonValueKind.Undefined } number &&
                (number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out _)))
                throw new ArgumentException($"{field} must be an integer.");
        var statuses = Field(args, "statuses");
        if (statuses.ValueKind != JsonValueKind.Undefined &&
            (statuses.ValueKind != JsonValueKind.Array ||
             statuses.EnumerateArray().Any(status => status.ValueKind != JsonValueKind.String)))
            throw new ArgumentException("statuses must be an array of strings.");
    }

    private sealed record ThreadTextItem(int Position, string Id, string Role, string Text, string? Sender);
    private static string RequireThreadId(JsonElement args) => Text(args, "threadId") is { Length: > 0 } id
        ? id : throw new ArgumentException("threadId is required.");
    private static int ReadInt(JsonElement args, string key, int fallback, int min, int max) =>
        Field(args, key) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var parsed)
            ? Math.Clamp(parsed, min, max) : fallback;
    private static bool IsTrue(JsonElement args, string name) => Field(args, name).ValueKind == JsonValueKind.True;
    private static string StatusLabel(ThreadStatus status) => status == ThreadStatus.Preparing ? "starting" : status.ToString().ToLowerInvariant();
    private static string Clip(string text, int max) =>
        text.Length <= max ? text : text[..(SplitsSurrogatePair(text, max) ? max - 1 : max)] + "…";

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
