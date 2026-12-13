namespace LiberCode.Core.Orchestration;

/// <summary>One local @ lookup against an existing path inventory. No filesystem access.</summary>
public sealed class ComposerPathSearch
{
    public sealed record Target(string EnvironmentId, string Cwd, string Query);
    public sealed record Input(string Cwd, string Query, int Limit);
    public sealed record Request(string EnvironmentId, Input Input);
    public Target SearchedTarget { get; }
    public string SearchedQuery => SearchedTarget.Query;
    public Task<IReadOnlyList<string>> Results { get; }
    public bool IsPending => !Results.IsCompleted;

    public ComposerPathSearch(Target target, Func<Request, Task<IReadOnlyList<string>>> search)
    {
        SearchedTarget = target with { Query = target.Query.Trim() };
        // Bound only the matcher input; two long queries sharing a prefix are
        // not interchangeable, and a UTF-16 pair must not be split in half.
        var length = Math.Min(SearchedQuery.Length, 256);
        if (length > 0 && char.IsHighSurrogate(SearchedQuery[length - 1])) length--;
        Results = search(new(target.EnvironmentId, new(target.Cwd, SearchedQuery[..length], 80)));
    }

    public static IReadOnlyList<string> Match(Input input, IReadOnlyList<string> paths, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.Limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(input.Limit, 80);
        token.ThrowIfCancellationRequested();
        var query = input.Query.Replace('\\', '/');
        // Preserve the native prefix, shortest basename, then inventory order.
        // The heap keeps the worst match first; never allocate controls or
        // even a label/escaped insertion string for a discarded candidate.
        var best = new PriorityQueue<string, (int Prefix, int Length, int Order)>(input.Limit);
        for (var i = 0; i < paths.Count; i++)
        {
            if ((i & 63) == 0) token.ThrowIfCancellationRequested();
            var path = paths[i];
            if (!path.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            var name = path.AsSpan(path.LastIndexOf('/') + 1);
            var priority = (name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 : 0, -name.Length, -i);
            if (best.Count < input.Limit) best.Enqueue(path, priority);
            else best.EnqueueDequeue(path, priority);
        }
        var matches = new string[best.Count];
        for (var i = matches.Length - 1; i >= 0; i--) matches[i] = best.Dequeue();
        return matches;
    }
}
