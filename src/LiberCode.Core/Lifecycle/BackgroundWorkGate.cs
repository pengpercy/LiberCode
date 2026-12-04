namespace LiberCode.Core.Lifecycle;

/// <summary>Bounds admission of a single class of background work to its owning lifetime.</summary>
public sealed class BackgroundWorkGate
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<object, Request> _activeRequests = [];
    private bool _closed;
    private int _cancellationFailureCount;

    public CancellationToken Token => _lifetime.Token;

    // Populated by the one close owner after its callbacks have finished.
    public int CancellationFailureCount => Volatile.Read(ref _cancellationFailureCount);

    public CancellationTokenSource? TryBegin()
    {
        lock (_gate)
            return _closed ? null : CancellationTokenSource.CreateLinkedTokenSource(Token);
    }

    /// <summary>Admits at most one concurrent request for the supplied identity.</summary>
    public Request? TryBeginDistinct(object key)
    {
        lock (_gate)
        {
            if (_closed || (_activeRequests.TryGetValue(key, out var active) &&
                            !active.Cancellation.IsCancellationRequested)) return null;
            var request = new Request(this, key, CancellationTokenSource.CreateLinkedTokenSource(Token));
            _activeRequests[key] = request;
            return request;
        }
    }

    public sealed class Request : IDisposable
    {
        private readonly BackgroundWorkGate _owner;
        private readonly object _key;
        private int _disposed;

        internal Request(BackgroundWorkGate owner, object key, CancellationTokenSource cancellation)
        {
            _owner = owner;
            _key = key;
            Cancellation = cancellation;
        }

        public CancellationTokenSource Cancellation { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Cancellation.Dispose();
            lock (_owner._gate)
                if (_owner._activeRequests.TryGetValue(_key, out var active) && ReferenceEquals(active, this))
                    _owner._activeRequests.Remove(_key);
        }
    }

    public bool Close()
    {
        lock (_gate)
        {
            if (_closed) return false;
            _closed = true;
            _activeRequests.Clear();
        }

        // Close admission before invoking callbacks, outside the lock. A
        // faulty callback must not make the close owner skip later cleanup.
        Volatile.Write(ref _cancellationFailureCount, BackgroundCancellation.Request(_lifetime));
        return true;
    }
}
