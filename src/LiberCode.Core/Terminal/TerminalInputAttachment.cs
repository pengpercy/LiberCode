namespace LiberCode.Core.Terminal;

/// <summary>Serializes input for one UI attachment across clipboard awaits. Not a process or transport queue.</summary>
public sealed class TerminalInputAttachment
{
    private CancellationTokenSource _owner = new();
    private Task _tail = Task.CompletedTask;

    public object Capture() => _owner;

    public void Invalidate()
    {
        var detached = _owner;
        _owner = new();
        _tail = Task.CompletedTask;
        detached.Cancel();
    }

    public bool IsCurrent(object owner) => ReferenceEquals(owner, _owner);

    public Task Enqueue(Func<object, CancellationToken, Task> send)
    {
        var owner = _owner;
        var previous = _tail;
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tail = delivered.Task;
        return SendInOrderAsync(previous, delivered, owner, send);
    }

    private async Task SendInOrderAsync(Task previous, TaskCompletionSource completion, CancellationTokenSource owner,
        Func<object, CancellationToken, Task> send)
    {
        try
        {
            var cancellation = owner.Token;
            await previous.WaitAsync(cancellation);
            if (IsCurrent(owner)) await send(owner, cancellation);
        }
        catch (OperationCanceledException) when (owner.IsCancellationRequested) { }
        finally { completion.TrySetResult(); }
    }
}
