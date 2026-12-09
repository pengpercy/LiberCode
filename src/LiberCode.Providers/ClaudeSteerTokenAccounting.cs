using LiberCode.Contracts;

namespace LiberCode.Providers;

/// <summary>Uses only root result segments independently identified by the owned steer admission.</summary>
internal sealed class ClaudeSteerTokenAccounting
{
    private const int MaximumSegments = 16;
    private const long MaximumCount = 9_007_199_254_740_991;
    private readonly HashSet<string> _measured = new(StringComparer.Ordinal);
    private ClaudeTurnUsage? _earlier;
    private bool _missingEvidence;

    public void Observe(string? id, ClaudeTurnUsage? usage)
    {
        if (id is null || usage is null || usage.Status == ClaudeUsageStatus.Unavailable ||
            _measured.Count >= MaximumSegments)
        {
            _missingEvidence = true;
            return;
        }
        if (!_measured.Add(id)) return;
        _missingEvidence |= usage.InputTokens is null || usage.OutputTokens is null;
        _earlier = _earlier is null ? usage : Add(_earlier, usage);
        _missingEvidence |= _earlier.InputTokens is null || _earlier.OutputTokens is null;
    }

    public ClaudeTurnUsage? Partial(bool hasSubagents) => _earlier is null ? null :
        _earlier with { Status = ClaudeUsageStatus.Partial, HasSubagents = hasSubagents || _earlier.HasSubagents };

    public ClaudeTurnUsage? Finish(ClaudeTurnUsage? final, bool exactFinal, bool hasSubagents)
    {
        if (!exactFinal) return Partial(hasSubagents);
        if (final is null || final.Status == ClaudeUsageStatus.Unavailable)
            return Partial(hasSubagents) ?? final;
        if (_earlier is null) return final with { Status = ClaudeUsageStatus.Partial };
        var total = Add(_earlier, final);
        return !_missingEvidence && final.Status == ClaudeUsageStatus.Complete &&
            total.InputTokens is not null && total.OutputTokens is not null ? total : total with { Status = ClaudeUsageStatus.Partial };
    }

    private static ClaudeTurnUsage Add(ClaudeTurnUsage a, ClaudeTurnUsage b) => new(
        ClaudeUsageStatus.Complete, a.HasSubagents || b.HasSubagents,
        Sum(a.InputTokens, b.InputTokens), Sum(a.CachedInputTokens, b.CachedInputTokens),
        Sum(a.CacheCreationTokens, b.CacheCreationTokens), Sum(a.OutputTokens, b.OutputTokens),
        Sum(a.ReasoningTokens, b.ReasoningTokens));

    private static long? Sum(long? a, long? b)
    {
        if (a is null && b is null) return null;
        var value = (a ?? 0) + (b ?? 0);
        return value <= MaximumCount ? value : null;
    }
}
