namespace LiberCode.Core.Lifecycle;

/// <summary>Bounds admission of a single class of background work to its owning lifetime.</summary>
public sealed class BackgroundWorkGate
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private bool _closed;

    public CancellationToken Token => _lifetime.Token;

    public CancellationTokenSource? TryBegin()
    {
        lock (_gate)
            return _closed ? null : CancellationTokenSource.CreateLinkedTokenSource(Token);
    }

    public bool Close()
    {
        lock (_gate)
        {
            if (_closed) return false;
            _closed = true;
        }

        // Close admission before invoking callbacks, outside the lock.
        _lifetime.Cancel();
        return true;
    }
}
