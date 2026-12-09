using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Local settled shelf presentation; does not write thread metadata.</summary>
public static class LocalSettledThreadOrder
{
    public static DateTimeOffset? EffectiveTimestamp(ThreadRecord thread, DateTimeOffset? settledAt)
    {
        if (settledAt is not null) return settledAt;
        var latestTurn = thread.Turns.LastOrDefault()?.Execution;
        var message = latestTurn?.UserMessageAt;
        var completed = latestTurn?.ProviderCompletedAt;
        var activity = completed is not null && (message is null || completed > message) ? completed : message;
        return activity ?? thread.LastActivityAt;
    }
}
