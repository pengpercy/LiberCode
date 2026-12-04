using System.ComponentModel;
using System.Diagnostics;

namespace LiberCode.Providers;

/// <summary>Serializes Claude stream-json writes and bounds cancellation teardown.</summary>
internal sealed class ClaudeTurnInput(Process process, CancellationToken caller) : IDisposable
{
    private static readonly TimeSpan InterruptGrace = TimeSpan.FromMilliseconds(300);
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly object _stopGate = new();
    private Task? _stop;
    private bool _promptWritten;
    private bool _completed;

    public bool IsCompleted => Volatile.Read(ref _completed);

    public async Task SendAsync(string frame, CancellationToken token, bool beginsTurn = false, Func<bool>? mayWrite = null)
    {
        await _writes.WaitAsync(token);
        try
        {
            caller.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            if (mayWrite is not null && !mayWrite()) return;
            await ProviderWire.SendAsync(process.StandardInput, frame, token);
            if (beginsTurn) Volatile.Write(ref _promptWritten, true);
        }
        finally { _writes.Release(); }
    }

    public void MarkCompleted() => Volatile.Write(ref _completed, true);

    public async Task CloseAsync(CancellationToken token)
    {
        await _writes.WaitAsync(token);
        try
        {
            caller.ThrowIfCancellationRequested();
            process.StandardInput.Close();
        }
        finally { _writes.Release(); }
    }

    // The token can be cancelled while the async iterator is paused on an approval.
    // Never wait synchronously in the callback, and never send a control reply to an
    // approval after it has been cancelled.
    public void RequestCancellation()
    {
        lock (_stopGate) _stop ??= Task.Run(InterruptAndStopAsync);
    }

    public async Task FinishAsync()
    {
        if (caller.IsCancellationRequested) RequestCancellation();
        Task? stopping;
        lock (_stopGate) stopping = _stop;
        if (stopping is null) ProviderProcess.Stop(process);
        else await stopping;
    }

    private async Task InterruptAndStopAsync()
    {
        using var grace = new CancellationTokenSource(InterruptGrace);
        try
        {
            await _writes.WaitAsync(grace.Token);
            try
            {
                // A startup rejection, process exit, or completed result must not
                // trigger an interrupt; the session hasn't started or is already done.
                if (!Volatile.Read(ref _promptWritten) || IsCompleted || process.HasExited) return;
                // See anthropics/claude-agent-sdk-python, _internal/query.py::interrupt.
                await ProviderWire.SendAsync(process.StandardInput,
                    """{"type":"control_request","request_id":"libercode-interrupt","request":{"subtype":"interrupt"}}""",
                    grace.Token);
            }
            finally { _writes.Release(); }

            // The caller's stream is cancelled independently. Do not process any
            // further output or approvals while giving the process a chance to exit.
            await process.WaitForExitAsync(grace.Token);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException or Win32Exception)
        {
            // Closing/stuck/older transports still receive the normal forced teardown.
        }
        finally { ProviderProcess.Stop(process); }
    }

    public void Dispose() => _writes.Dispose();
}
