namespace LiberCode.Core.Git;

/// <summary>Process-local, non-reentrant FIFO for a Git common directory; Git still arbitrates other processes.</summary>
internal sealed class WorktreeMutationQueue(StringComparer comparer)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(comparer);

    internal bool IsActive(string key)
    {
        lock (_gate) return _entries.ContainsKey(key);
    }

    internal Task<IDisposable> AcquireAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Waiter waiter;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                _entries.Add(key, entry = new Entry(key));
                return Task.FromResult<IDisposable>(new Lease(this, entry));
            }

            waiter = new(entry);
            waiter.Node = entry.Waiting.AddLast(waiter);
        }
        return WaitAsync(waiter, token);
    }

    private async Task<IDisposable> WaitAsync(Waiter waiter, CancellationToken token)
    {
        using var registration = token.UnsafeRegister(
            (state, cancelled) => Cancel((Waiter)state!, cancelled), waiter);
        var lease = await waiter.Completion.Task.ConfigureAwait(false);
        if (!token.IsCancellationRequested) return lease;
        // Cancellation after dequeue but before returning ownership cannot
        // enter the caller's mutation or leave the key permanently held.
        lease.Dispose();
        token.ThrowIfCancellationRequested();
        return lease;
    }

    private void Cancel(Waiter waiter, CancellationToken token)
    {
        lock (_gate)
        {
            if (waiter.Node is not { } node) return;
            waiter.Entry.Waiting.Remove(node);
            waiter.Node = null;
            waiter.Completion.TrySetCanceled(token);
        }
    }

    private void Release(Entry entry)
    {
        lock (_gate)
        {
            if (entry.Waiting.First is not { } next)
            {
                _entries.Remove(entry.Key);
                return;
            }
            entry.Waiting.RemoveFirst();
            next.Value.Node = null;
            next.Value.Completion.SetResult(new Lease(this, entry));
        }
    }

    private sealed class Entry(string key)
    {
        public string Key { get; } = key;
        public LinkedList<Waiter> Waiting { get; } = [];
    }

    private sealed class Waiter(Entry entry)
    {
        public Entry Entry { get; } = entry;
        public LinkedListNode<Waiter>? Node { get; set; }
        public TaskCompletionSource<IDisposable> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lease(WorktreeMutationQueue queue, Entry entry) : IDisposable
    {
        private WorktreeMutationQueue? _queue = queue;

        public void Dispose() => Interlocked.Exchange(ref _queue, null)?.Release(entry);
    }
}
