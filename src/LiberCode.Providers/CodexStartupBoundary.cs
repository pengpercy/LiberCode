namespace LiberCode.Providers;

// Optional by design: only a persistently owned, direct desktop Codex
// Composer operation opts into this local gate. It does not enable retries.
public sealed record CodexStartupBoundary(
    Func<CancellationToken, ValueTask<bool>> BeforeCompatibilityFallback,
    Func<CancellationToken, ValueTask<bool>> BeforeFirstPromptWrite,
    Func<ValueTask<bool>> AbandonBeforePhysicalWrite,
    Func<CancellationToken, ValueTask<bool>> OnProviderAcceptedPrompt);
