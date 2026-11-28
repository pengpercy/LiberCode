using System.Collections.Concurrent;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public interface IOrchestrationEngine
{
    IReadOnlyList<ThreadRecord> ListThreads();
    ThreadRecord? GetThread(string threadId);
    ThreadRecord CreateThread(string projectId, string projectName, string title, ModelSelection selection, RuntimeMode defaultMode = RuntimeMode.Auto);
    ChatTurnRecord AppendTurn(string threadId, string userPrompt, string assistantReply, ModelSelection selection, IReadOnlyList<TurnActivityItem>? activities = null, IReadOnlyList<InlineFileReference>? files = null);
    ThreadRecord SwitchModel(string threadId, ModelSelection newSelection);
    ThreadRecord SetRuntimeMode(string threadId, RuntimeMode mode);
    IReadOnlyList<OrchestrationEvent> GetEvents(string threadId);
}

public sealed class InMemoryOrchestrationEngine : IOrchestrationEngine
{
    private readonly ConcurrentDictionary<string, ThreadRecord> _threads = new(StringComparer.Ordinal);
    private readonly List<OrchestrationEvent> _events = [];
    private readonly Lock _sync = new();
    private long _seq;

    public IReadOnlyList<ThreadRecord> ListThreads() => _threads.Values.ToList();

    public ThreadRecord? GetThread(string threadId) =>
        _threads.TryGetValue(threadId, out var thread) ? thread : null;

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
            Turns: []);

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
        IReadOnlyList<InlineFileReference>? files = null)
    {
        lock (_sync)
        {
            if (!_threads.TryGetValue(threadId, out var existing))
                throw new KeyNotFoundException($"Thread not found: {threadId}");

            var turn = new ChatTurnRecord(
                TurnId: $"turn:{Guid.NewGuid():N}",
                UserMessage: userPrompt,
                AssistantMarkdown: assistantReply,
                ProviderLabel: selection.Driver.ToString(),
                ModelLabel: $"{selection.ModelId} · {selection.Effort}",
                WorkedDurationLabel: "工作了 18 秒",
                Timestamp: DateTime.Now.ToString("HH:mm"),
                Activities: activities ?? [],
                ReferencedFiles: files ?? []);

            var drivers = existing.ParticipatingDrivers.Contains(selection.Driver)
                ? existing.ParticipatingDrivers
                : [.. existing.ParticipatingDrivers, selection.Driver];

            var updated = existing with
            {
                Selection = selection,
                Status = ThreadStatus.Completed,
                UpdatedRelative = "刚刚",
                ParticipatingDrivers = drivers,
                Turns = [.. existing.Turns, turn]
            };

            _threads[threadId] = updated;
            RecordEvent(threadId, "turn.completed", JsonSerializer.Serialize(turn, LiberCodeJsonContext.Default.ChatTurnRecord));
            return turn;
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
    {
        lock (_sync)
        {
            if (!_threads.TryGetValue(threadId, out var existing))
                throw new KeyNotFoundException($"Thread not found: {threadId}");

            var updated = existing with { RuntimeMode = mode };
            _threads[threadId] = updated;
            RecordEvent(threadId, "thread.runtime_mode_changed", $"\"{mode}\"");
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
