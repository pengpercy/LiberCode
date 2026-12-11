namespace LiberCode.Core.Orchestration;

/// <summary>Only cancels work owned by the named draft; a new visit gets new operations.</summary>
public sealed class ComposerDraftOperations
{
    private readonly object _gate = new();
    private readonly Dictionary<string, HashSet<Operation>> _byDraft = new(StringComparer.Ordinal);

    public Operation Begin(string draft, CancellationToken owner)
    {
        var operation = new Operation(this, draft, owner);
        lock (_gate)
        {
            if (!_byDraft.TryGetValue(draft, out var operations))
                _byDraft.Add(draft, operations = []);
            operations.Add(operation);
        }
        return operation;
    }

    public async Task CancelAsync(string draft)
    {
        HashSet<Operation>? detached;
        lock (_gate)
            if (!_byDraft.Remove(draft, out detached)) return;

        // Reentrant completion may remove itself or start the next visit.
        // Neither action changes this detached group.
        await Task.WhenAll(detached.Select(operation => operation.CancelAsync())).ConfigureAwait(false);
    }

    private void Complete(string draft, Operation operation)
    {
        lock (_gate)
            if (_byDraft.TryGetValue(draft, out var operations) && operations.Remove(operation) && operations.Count == 0)
                _byDraft.Remove(draft);
    }

    public sealed class Operation : IDisposable
    {
        private readonly ComposerDraftOperations _operations;
        private readonly string _draft;
        private readonly object _gate = new();
        private readonly CancellationTokenSource _stop;
        private Task? _cancellation;
        private bool _disposed;

        internal Operation(ComposerDraftOperations operations, string draft, CancellationToken owner)
        {
            _operations = operations;
            _draft = draft;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(owner);
            Token = _stop.Token;
        }

        public CancellationToken Token { get; }

        internal Task CancelAsync()
        {
            lock (_gate)
                return _disposed ? Task.CompletedTask : _cancellation ??= _stop.CancelAsync();
        }

        public void Dispose()
        {
            Task? cancellation;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                cancellation = _cancellation;
            }
            _operations.Complete(_draft, this);
            if (cancellation is { IsCompleted: false }) _ = DisposeAfterCallbacksAsync(cancellation);
            else _stop.Dispose();
        }

        private async Task DisposeAfterCallbacksAsync(Task callbacks)
        {
            try { await callbacks.ConfigureAwait(false); }
            catch { /* The cancel caller observes the callback failure. */ }
            finally { _stop.Dispose(); }
        }
    }
}
