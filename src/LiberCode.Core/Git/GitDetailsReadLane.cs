namespace LiberCode.Core.Git;

/// <summary>
/// Independent process-wide admission for ordinary local reads in Details.
/// A read can issue sequential Git queries; never hold its permit across a
/// hosting request, a dispatcher callback, a mutation, or another lane entry.
/// </summary>
public sealed class GitDetailsReadLane
{
    public static GitDetailsReadLane Background { get; } = new(2);
    public static GitDetailsReadLane Picker { get; } = new(8);

    private readonly SemaphoreSlim _available;

    private GitDetailsReadLane(int limit) => _available = new(limit, limit);

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> start, CancellationToken token)
    {
        await _available.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            return await start(token);
        }
        finally
        {
            _available.Release();
        }
    }
}
