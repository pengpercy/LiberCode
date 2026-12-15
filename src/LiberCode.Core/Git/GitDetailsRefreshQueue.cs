namespace LiberCode.Core.Git;

/// <summary>One active local read and one shared trailing refresh per details owner.</summary>
public sealed class GitDetailsRefreshQueue
{
    private sealed class Request(Func<Task> read)
    {
        public Func<Task> Read = read;
        public bool Admitted;
        public readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly object _sync = new();
    private object? _owner;
    private Request? _active;
    private Request? _trailing;

    public void Invalidate()
    {
        Request? dropped;
        Request? unstarted;
        lock (_sync)
        {
            dropped = _trailing;
            unstarted = _active is { Admitted: false } ? _active : null;
            _owner = null;
            _active = _trailing = null;
        }
        dropped?.Completion.TrySetCanceled();
        unstarted?.Completion.TrySetCanceled();
    }

    public Task RequestAsync(object owner, Func<Task> read)
    {
        Request request;
        Request? dropped = null;
        Request? unstarted = null;
        lock (_sync)
        {
            if (!Equals(_owner, owner))
            {
                dropped = _trailing;
                unstarted = _active is { Admitted: false } ? _active : null;
                _owner = owner;
                _active = _trailing = null;
            }
            if (_active is not null)
            {
                request = _trailing ??= new(read);
                // All waiting callers share the read, but its projection belongs
                // to the newest request (for example after a newer picker visit).
                request.Read = read;
                return request.Completion.Task;
            }
            _active = request = new(read);
        }
        dropped?.Completion.TrySetCanceled();
        unstarted?.Completion.TrySetCanceled();
        _ = RunAsync(request);
        return request.Completion.Task;
    }

    private async Task RunAsync(Request request)
    {
        Exception? error;
        while (true)
        {
            // Promotion is not admission. A new owner may have invalidated
            // this request between completing the prior read and this point.
            lock (_sync)
            {
                if (!ReferenceEquals(_active, request)) return;
                request.Admitted = true;
            }

            error = null;
            try { await request.Read().ConfigureAwait(false); }
            catch (Exception caught) { error = caught; }

            Request? next = null;
            lock (_sync)
            {
                if (ReferenceEquals(_active, request))
                {
                    _active = next = _trailing;
                    _trailing = null;
                }
            }
            if (error is OperationCanceledException canceled)
                request.Completion.TrySetCanceled(canceled.CancellationToken);
            else if (error is not null)
                request.Completion.TrySetException(error);
            else
                request.Completion.TrySetResult();
            if (next is null) return;
            request = next;
        }
    }
}
