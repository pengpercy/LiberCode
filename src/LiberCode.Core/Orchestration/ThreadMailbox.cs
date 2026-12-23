using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.Core.Orchestration;

public sealed record ThreadSendRequest(string ThreadId, string Message, string Mode, bool FreshContext, string? ClientRequestId);

public sealed record ThreadDelivery(
    string RunId, string MessageId, string SenderThreadId, string SenderTitle, string ThreadId, string Message,
    ModelSelection Selection, RuntimeMode RuntimeMode, InteractionMode InteractionMode, bool FreshContext,
    string Delivery, ThreadStatus Status, long QueueOrder, bool EnforceLimits = false)
{
    [JsonIgnore]
    public bool IsActive => Status is ThreadStatus.Queued or ThreadStatus.Starting or ThreadStatus.Running or ThreadStatus.Waiting;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThreadDelivery))]
internal sealed partial class ThreadDeliveryJson : JsonSerializerContext;

/// <summary>Durable receipts and status notifications for messages sent between existing conversations.</summary>
public sealed class ThreadMailbox
{
    private static readonly TimeSpan ExternalCommitPollInterval = TimeSpan.FromMilliseconds(250);
    private readonly SqliteOrchestrationEngine? _store;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ThreadDelivery> _messages = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ThreadMailbox(IOrchestrationEngine engine)
    {
        _store = engine as SqliteOrchestrationEngine;
        foreach (var saved in _store?.ReadActiveThreadDeliveries() ?? [])
        {
            var target = engine.GetThread(saved.ThreadId);
            var execution = target?.Turns.LastOrDefault(turn => turn.Execution?.DeliveryRunId == saved.RunId)?.Execution;
            var status = execution is not null && IsTerminal(execution.Status) ? execution.Status :
                saved.Status != ThreadStatus.Queued ? ThreadStatus.Interrupted :
                target is null ? ThreadStatus.Cancelled : ThreadStatus.Queued;
            if (status != saved.Status)
                Mutate(saved.RunId, current => current?.Status == saved.Status ? current with { Status = status } : current);
        }
    }

    internal static bool IsTerminal(ThreadStatus status) =>
        status is ThreadStatus.Completed or ThreadStatus.Interrupted or ThreadStatus.Failed or ThreadStatus.Cancelled;

    public static string RunIdFor(string sender, string? requestId)
    {
        var id = requestId is null ? Guid.NewGuid().ToString("N") :
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sender + "\0" + requestId))).ToLowerInvariant();
        return $"delivery:{id}";
    }

    public ThreadDelivery? Get(string runId)
    {
        lock (_gate) return Read(runId);
    }

    public IReadOnlyList<ThreadDelivery> Queued()
    {
        lock (_gate)
            return ReadAll().Where(row => row.Status == ThreadStatus.Queued).OrderBy(row => row.QueueOrder).ToArray();
    }

    public ThreadDelivery? Latest(string threadId)
    {
        lock (_gate)
            return _store is null ? _messages.Values.LastOrDefault(row => row.ThreadId == threadId)
            : _store.ReadLatestThreadDelivery(threadId);
    }

    public void Accept(ThreadDelivery message)
    {
        if (!TryAccept(message, out _))
            throw new InvalidOperationException("The client request already has a delivery receipt.");
    }

    public bool TryAccept(ThreadDelivery message, out ThreadDelivery receipt)
    {
        lock (_gate)
        {
            var accepted = false;
            receipt = Mutate(message.RunId, current =>
            {
                if (current is not null) return current;
                accepted = true;
                return message;
            })!;
            return accepted;
        }
    }

    public bool TryStart(string runId)
    {
        lock (_gate)
        {
            var claimed = false;
            Mutate(runId, current =>
            {
                if (current is not { Status: ThreadStatus.Queued }) return current;
                claimed = true;
                return current with { Status = ThreadStatus.Starting };
            });
            return claimed;
        }
    }

    public void SetStatus(string runId, ThreadStatus status)
    {
        lock (_gate)
        {
            Mutate(runId, current => current is { IsActive: true } ? current with { Status = status } : current);
            // The SQLite turn and its terminal receipt are committed together;
            // wake current waiters even when the receipt already has this status.
            SignalChange();
        }
    }

    public void CancelIfQueued(string runId)
    {
        lock (_gate)
            Mutate(runId, current => current is { Status: ThreadStatus.Queued }
                ? current with { Status = ThreadStatus.Cancelled } : current);
    }

    // Side-pane removal has stronger owner admission than generic cancellation.
    // No in-memory/non-persistent fallback can manufacture a scoped receipt.
    public bool TryCancelOwnedLocalSideFollowUp(string parentId, string projectId, string childId,
        LocalSideQueuedFollowUp expected)
    {
        lock (_gate)
        {
            if (_store?.TryCancelOwnedLocalSideFollowUp(parentId, projectId, childId, expected) != true)
                return false;
            SignalChange();
            return true;
        }
    }

    public void Promote(string runId)
    {
        lock (_gate)
        {
            if (Read(runId) is not { Status: ThreadStatus.Queued } selected) return;
            var first = ReadAll().Where(row => row.ThreadId == selected.ThreadId && row.Status == ThreadStatus.Queued)
                .Select(row => row.QueueOrder).DefaultIfEmpty(selected.QueueOrder).Min();
            Mutate(runId, current => current is { Status: ThreadStatus.Queued } && current.QueueOrder > first
                ? current with { QueueOrder = first - 1 } : current);
        }
    }

    public async Task<(ThreadDelivery Delivery, bool TimedOut)> WaitAsync(string threadId, string runId,
        TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        while (true)
        {
            Task changed;
            ThreadDelivery delivery;
            lock (_gate)
            {
                delivery = Read(runId) is { } match && match.ThreadId == threadId
                    ? match : throw new KeyNotFoundException("Run not found in this thread.");
                if (!delivery.IsActive || delivery.Status == ThreadStatus.Waiting) return (delivery, false);
                changed = _changed.Task;
            }
            try
            {
                // The local pulse is immediate, but another SQLite connection
                // can commit without access to this instance's signal.
                if (_store is null) await changed.WaitAsync(deadline.Token);
                else await changed.WaitAsync(ExternalCommitPollInterval, deadline.Token);
            }
            catch (TimeoutException) when (_store is not null) { /* Re-read the committed receipt. */ }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                var current = Get(runId);
                if (current is null || current.ThreadId != threadId)
                    throw new KeyNotFoundException("Run not found in this thread.");
                return (current, current.IsActive && current.Status != ThreadStatus.Waiting);
            }
        }
    }

    private ThreadDelivery? Read(string runId) => _store is null
        ? _messages.GetValueOrDefault(runId) : _store.ReadThreadDelivery(runId);

    private IEnumerable<ThreadDelivery> ReadAll() => _store is null ? _messages.Values : _store.ReadActiveThreadDeliveries();

    private ThreadDelivery? Mutate(string runId, Func<ThreadDelivery?, ThreadDelivery?> change)
    {
        // Most updates accompany a status transition; the same pulse also
        // handles a terminal receipt committed by AppendTurn.
        var changed = false;
        ThreadDelivery? Apply(ThreadDelivery? current)
        {
            var result = change(current);
            changed = result is not null && result != current;
            return result;
        }

        var updated = _store is null ? Apply(_messages.GetValueOrDefault(runId)) : _store.MutateThreadDelivery(runId, Apply);
        if (changed)
        {
            if (_store is null) _messages[runId] = updated!;
            SignalChange();
        }
        return updated;
    }

    private void SignalChange()
    {
        var previous = _changed;
        _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.TrySetResult();
    }
}
