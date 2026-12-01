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
    private readonly SqliteOrchestrationEngine? _store;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ThreadDelivery> _messages = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ThreadMailbox(IOrchestrationEngine engine)
    {
        _store = engine as SqliteOrchestrationEngine;
        foreach (var saved in _store?.ReadThreadDeliveries() ?? [])
        {
            _messages.Add(saved.RunId, saved);
            if (saved.Status == ThreadStatus.Queued)
            {
                if (engine.GetThread(saved.ThreadId) is null)
                    SetStatus(saved.RunId, ThreadStatus.Cancelled);
            }
            else if (saved.IsActive)
            {
                // A crashed host may have sent the prompt already. Reconcile a saved reply and never replay in-flight work.
                var execution = engine.GetThread(saved.ThreadId)?.Turns.LastOrDefault(turn => turn.Execution?.DeliveryRunId == saved.RunId)?.Execution;
                SetStatus(saved.RunId, execution?.Status ?? ThreadStatus.Interrupted);
            }
        }
    }

    public static string RunIdFor(string sender, string? requestId)
    {
        var id = requestId is null ? Guid.NewGuid().ToString("N") :
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sender + "\0" + requestId))).ToLowerInvariant();
        return $"delivery:{id}";
    }

    public ThreadDelivery? Get(string runId)
    {
        lock (_gate) return _messages.GetValueOrDefault(runId);
    }

    public IReadOnlyList<ThreadDelivery> Queued()
    {
        lock (_gate)
            return _messages.Values.Where(row => row.Status == ThreadStatus.Queued).OrderBy(row => row.QueueOrder).ToArray();
    }

    public ThreadDelivery? Latest(string threadId)
    {
        lock (_gate)
            return _messages.Values.LastOrDefault(row => row.ThreadId == threadId);
    }

    public void Accept(ThreadDelivery message)
    {
        lock (_gate)
        {
            if (_messages.ContainsKey(message.RunId))
                throw new InvalidOperationException("The client request already has a delivery receipt.");
            Save(message);
        }
    }

    public void SetStatus(string runId, ThreadStatus status)
    {
        lock (_gate)
        {
            if (_messages.GetValueOrDefault(runId) is not { IsActive: true } current) return;
            var updated = current with { Status = status };
            if (updated != current) Save(updated);
        }
    }

    public void Promote(string runId)
    {
        lock (_gate)
        {
            if (_messages.GetValueOrDefault(runId) is not { Status: ThreadStatus.Queued } current) return;
            var first = _messages.Values.Where(row => row.ThreadId == current.ThreadId && row.Status == ThreadStatus.Queued)
                .Min(row => row.QueueOrder);
            if (current.QueueOrder != first) Save(current with { QueueOrder = first - 1 });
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
                delivery = _messages.GetValueOrDefault(runId) is { } match && match.ThreadId == threadId
                    ? match : throw new KeyNotFoundException("Run not found in this thread.");
                if (!delivery.IsActive || delivery.Status == ThreadStatus.Waiting) return (delivery, false);
                changed = _changed.Task;
            }
            try { await changed.WaitAsync(deadline.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                var current = Get(runId)!;
                return (current, current.IsActive && current.Status != ThreadStatus.Waiting);
            }
        }
    }

    private void Save(ThreadDelivery message)
    {
        _store?.WriteThreadDelivery(message);
        _messages[message.RunId] = message;
        var previous = _changed;
        _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.TrySetResult();
    }
}
