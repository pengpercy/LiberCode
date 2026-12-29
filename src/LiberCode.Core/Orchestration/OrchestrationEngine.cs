using System.Collections.Concurrent;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public interface IOrchestrationEngine
{
    IReadOnlyList<ThreadRecord> ListThreads();
    ThreadRecord? GetThread(string threadId);
    ThreadRecord CreateThread(string projectId, string projectName, string title, ModelSelection selection, RuntimeMode defaultMode = RuntimeMode.Auto);
    ThreadRecord ForkThread(ThreadRecord source, string turnId, string title);
    ChatTurnRecord AppendTurn(string threadId, string userPrompt, string assistantReply, ModelSelection selection,
        IReadOnlyList<TurnActivityItem>? activities = null, IReadOnlyList<InlineFileReference>? files = null,
        IReadOnlyList<MessageAttachment>? attachments = null, TurnExecutionInfo? execution = null, TurnWorkLog? workLog = null,
        TurnReplyReference? replyTo = null);
    ThreadRecord SwitchModel(string threadId, ModelSelection newSelection);
    ThreadRecord SetRuntimeMode(string threadId, RuntimeMode mode);
    ThreadRecord SetInteractionMode(string threadId, InteractionMode mode);
    IReadOnlyList<OrchestrationEvent> GetEvents(string threadId);
}

public sealed class InMemoryOrchestrationEngine : IOrchestrationEngine
{
    private readonly ConcurrentDictionary<string, ThreadRecord> _threads = new(StringComparer.Ordinal);
    private readonly List<OrchestrationEvent> _events = [];
    private readonly Lock _sync = new();
    private long _seq;

    public InMemoryOrchestrationEngine(IReadOnlyList<ThreadRecord>? initialThreads = null)
    {
        if (initialThreads is not null)
            foreach (var thread in initialThreads) _threads[thread.ThreadId] = thread;
    }

    public IReadOnlyList<ThreadRecord> ListThreads() => _threads.Values.ToList();

    public ThreadRecord? GetThread(string threadId) =>
        _threads.TryGetValue(threadId, out var thread) ? thread : null;

    public void DeleteProject(string projectId)
    {
        lock (_sync)
        {
            var ids = _threads.Values.Where(thread => thread.ProjectId == projectId)
                .Select(thread => thread.ThreadId).ToHashSet();
            foreach (var id in ids) _threads.TryRemove(id, out _);
            _events.RemoveAll(item => ids.Contains(item.ThreadId));
        }
    }

    public ThreadRecord CreateThread(
        string projectId,
        string projectName,
        string title,
        ModelSelection selection,
        RuntimeMode defaultMode = RuntimeMode.Auto)
    {
        var id = $"thread:{Guid.NewGuid():N}";
        var monogram = projectName.Length >= 2 ? projectName[..2].ToUpperInvariant() : projectName.ToUpperInvariant();
        var record = new ThreadRecord(
            ThreadId: id,
            ProjectId: projectId,
            ProjectName: projectName,
            ProjectMonogram: monogram,
            Title: title,
            DeviceLabel: Environment.MachineName,
            Status: ThreadStatus.Idle,
            UpdatedRelative: "刚刚",
            Selection: selection,
            RuntimeMode: defaultMode,
            InteractionMode: InteractionMode.Default,
            IsPinned: false,
            IsSettled: false,
            ParticipatingDrivers: [selection.Driver],
            Turns: []) { LastActivityAt = DateTimeOffset.UtcNow };

        _threads[id] = record;
        RecordEvent(id, "thread.created", JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord));
        return record;
    }

    public ChatTurnRecord AppendTurn(
        string threadId,
        string userPrompt,
        string assistantReply,
        ModelSelection selection,
        IReadOnlyList<TurnActivityItem>? activities = null,
        IReadOnlyList<InlineFileReference>? files = null,
        IReadOnlyList<MessageAttachment>? attachments = null, TurnExecutionInfo? execution = null, TurnWorkLog? workLog = null,
        TurnReplyReference? replyTo = null)
    {
        lock (_sync)
        {
            if (!_threads.TryGetValue(threadId, out var existing))
                throw new KeyNotFoundException($"Thread not found: {threadId}");

            execution = ClaudeChecklistLifecycle.ValidateForAppend(existing, execution, activities);
            var turn = new ChatTurnRecord(
                TurnId: $"turn:{Guid.NewGuid():N}",
                UserMessage: userPrompt,
                AssistantMarkdown: assistantReply,
                ProviderLabel: selection.Driver.ToString(),
                ModelLabel: $"{selection.ModelId} · {selection.Effort}",
                WorkedDurationLabel: "",
                Timestamp: DateTime.Now.ToString("HH:mm"),
                Activities: activities ?? [],
                ReferencedFiles: files ?? [],
                Attachments: attachments,
                Execution: execution, WorkLog: workLog, ReplyTo: replyTo);

            var drivers = existing.ParticipatingDrivers.Contains(selection.Driver)
                ? existing.ParticipatingDrivers
                : [.. existing.ParticipatingDrivers, selection.Driver];

            var updated = existing with
            {
                Selection = execution is null ? selection : existing.Selection,
                Status = execution?.Status ?? ThreadStatus.Completed,
                UpdatedRelative = "刚刚",
                LastActivityAt = DateTimeOffset.UtcNow,
                ParticipatingDrivers = drivers,
                Turns = [.. existing.Turns, turn]
            };

            _threads[threadId] = updated;
            RecordEvent(threadId, "turn.completed", JsonSerializer.Serialize(turn, LiberCodeJsonContext.Default.ChatTurnRecord));
            return turn;
        }
    }

    public ThreadRecord ForkThread(ThreadRecord source, string turnId, string title)
    {
        lock (_sync)
        {
            // As in the durable engine, the supplied record may be stale.
            // Resolve the current source under the same lock as deletion.
            if (!_threads.TryGetValue(source.ThreadId, out var current))
                throw new KeyNotFoundException($"Thread not found: {source.ThreadId}");
            var fork = ThreadFork.Create(current, turnId, title);
            _threads[fork.ThreadId] = fork;
            RecordEvent(fork.ThreadId, "thread.created", JsonSerializer.Serialize(fork, LiberCodeJsonContext.Default.ThreadRecord));
            return fork;
        }
    }

    public ThreadRecord SwitchModel(string threadId, ModelSelection newSelection)
    {
        lock (_sync)
        {
            if (!_threads.TryGetValue(threadId, out var existing))
                throw new KeyNotFoundException($"Thread not found: {threadId}");

            var updated = existing with { Selection = newSelection };
            _threads[threadId] = updated;
            RecordEvent(threadId, "thread.model_switched", JsonSerializer.Serialize(newSelection, LiberCodeJsonContext.Default.ModelSelection));
            return updated;
        }
    }

    public ThreadRecord SetRuntimeMode(string threadId, RuntimeMode mode)
        => SetMode(threadId, thread => thread with { RuntimeMode = mode }, "thread.runtime_mode_changed", mode.ToString());

    public ThreadRecord SetInteractionMode(string threadId, InteractionMode mode)
        => SetMode(threadId, thread => thread with { InteractionMode = mode }, "thread.interaction_mode_changed", mode.ToString());

    private ThreadRecord SetMode(string threadId, Func<ThreadRecord, ThreadRecord> change, string eventType, string mode)
    {
        lock (_sync)
        {
            if (!_threads.TryGetValue(threadId, out var existing))
                throw new KeyNotFoundException($"Thread not found: {threadId}");

            var updated = change(existing);
            _threads[threadId] = updated;
            RecordEvent(threadId, eventType, $"\"{mode}\"");
            return updated;
        }
    }

    public IReadOnlyList<OrchestrationEvent> GetEvents(string threadId)
    {
        lock (_sync)
        {
            return _events.Where(e => e.ThreadId == threadId).ToList();
        }
    }

    private void RecordEvent(string threadId, string eventType, string payloadJson)
    {
        lock (_sync)
        {
            _events.Add(new OrchestrationEvent(++_seq, threadId, eventType, DateTimeOffset.UtcNow, payloadJson));
        }
    }
}
