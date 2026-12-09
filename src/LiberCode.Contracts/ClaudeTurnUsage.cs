namespace LiberCode.Contracts;

public enum ClaudeUsageStatus { Unavailable, Partial, Complete }

/// <summary>Provider-reported counters for one root turn, not process-wide billing.</summary>
public sealed record ClaudeTurnUsage(ClaudeUsageStatus Status, bool HasSubagents,
    long? InputTokens = null, long? CachedInputTokens = null, long? CacheCreationTokens = null,
    long? OutputTokens = null, long? ReasoningTokens = null);
