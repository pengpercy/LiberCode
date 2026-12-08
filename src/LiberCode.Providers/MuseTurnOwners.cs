namespace LiberCode.Providers;

/// <summary>One active MSP turn per app owner and exact native ID on this router.</summary>
internal sealed class MuseTurnOwners
{
    private readonly object _gate = new();
    private readonly HashSet<string> _threads = new(StringComparer.Ordinal);
    private readonly HashSet<string> _nativeIds = new(StringComparer.Ordinal);

    internal Ticket? TryAcquire(string? owner, string sessionId)
    {
        lock (_gate)
        {
            if (_nativeIds.Contains(sessionId) || owner is not null && _threads.Contains(owner))
                return null;
            _nativeIds.Add(sessionId);
            if (owner is not null) _threads.Add(owner);
            return new Ticket(this, owner, sessionId);
        }
    }

    internal sealed class Ticket(MuseTurnOwners lease, string? owner, string sessionId) : IDisposable
    {
        private int _disposed;
        private string? _replacement;

        internal bool TryReserveReplacement(string replacement)
        {
            lock (lease._gate)
            {
                if (_disposed != 0 || _replacement is not null || !lease._nativeIds.Add(replacement))
                    return false;
                _replacement = replacement;
                return true;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (lease._gate)
            {
                lease._nativeIds.Remove(sessionId);
                if (_replacement is not null) lease._nativeIds.Remove(_replacement);
                if (owner is not null) lease._threads.Remove(owner);
            }
        }
    }
}
