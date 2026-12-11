namespace LiberCode.Core.Terminal;

/// <summary>Serializes input for one UI attachment across clipboard awaits. Not a process or transport queue.</summary>
public sealed class TerminalInputAttachment
{
    private CancellationTokenSource _owner = new();
    private Task _tail = Task.CompletedTask;

    public object Capture() => _owner;

    public void Invalidate()
    {
        using var detached = _owner;
        _owner = new();
        _tail = Task.CompletedTask;
        detached.Cancel();
    }

    public bool IsCurrent(object owner) => ReferenceEquals(owner, _owner);

    public void Send<TTarget, TInput>(TTarget target, TInput input, Action<TTarget, TInput> send,
        Action<Exception> reportFailure)
    {
        // Do not even allocate a deferred delegate for ordinary typing.
        if (_tail.IsCompleted)
            InvokeSend(target, input, send, reportFailure);
        else
            DeferSend(target, input, send, reportFailure);
    }

    private void DeferSend<TTarget, TInput>(TTarget target, TInput input, Action<TTarget, TInput> send,
        Action<Exception> reportFailure) =>
        _ = Enqueue((_, _) =>
        {
            InvokeSend(target, input, send, reportFailure);
            return Task.CompletedTask;
        });

    private static void InvokeSend<TTarget, TInput>(TTarget target, TInput input, Action<TTarget, TInput> send,
        Action<Exception> reportFailure)
    {
        try { send(target, input); }
        catch (Exception error) { reportFailure(error); }
    }

    public Task Enqueue(Func<object, CancellationToken, Task> send)
    {
        var owner = _owner;
        var previous = _tail;
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tail = delivered.Task;
        return SendInOrderAsync(previous, delivered, owner, owner.Token, send);
    }

    private async Task SendInOrderAsync(Task previous, TaskCompletionSource completion, object owner,
        CancellationToken cancellation, Func<object, CancellationToken, Task> send)
    {
        try
        {
            await previous.WaitAsync(cancellation);
            if (IsCurrent(owner)) await send(owner, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { completion.TrySetResult(); }
    }
}
