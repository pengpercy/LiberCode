namespace LiberCode.Contracts;

// Reported counters only. Cached input is a subset of input, not additional usage.
// Null means unavailable; zero is a real measurement. Not an invoice.
public sealed record CodexTokenCounts(long? Input, long? CachedInput, long? Output, long? ReasoningOutput,
    long? CacheWriteInput = null);

public sealed record CodexTurnUsage(
    CodexTokenCounts ObservedTurn,
    CodexTokenCounts LastResponse,
    CodexTokenCounts ThreadTotal,
    long? ModelContextWindow,
    bool TurnCompleted,
    bool HasSubagents = false);
