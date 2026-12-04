using System.Diagnostics;

namespace LiberCode.Providers;

/// <summary>Give a completed, short local Codex probe a bounded opportunity to exit on stdin EOF.</summary>
internal static class CodexProbeCompletion
{
    private static readonly TimeSpan ExitGrace = TimeSpan.FromMilliseconds(450);

    internal static async Task FinishAsync(Process process, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || process.HasExited) return;
        using var grace = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        grace.CancelAfter(ExitGrace);

        try
        {
            // RequestAsync flushed every request and the short probe has no more writers.
            process.StandardInput.Close();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            return; // The owner's normal Dispose fallback still stops a live process.
        }

        // A provider may emit final output on EOF. Drain without retaining it so a full
        // pipe cannot block normal shutdown. Do not wait for an inherited pipe from an
        // already-exited provider; close/cancel the drain as soon as the child exits.
        _ = DiscardOutputAsync(process.StandardOutput, grace.Token);
        try { await process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (grace.IsCancellationRequested) { }
        finally { await grace.CancelAsync().ConfigureAwait(false); }
    }

    private static async Task DiscardOutputAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        try
        {
            var buffer = new char[4096];
            while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) > 0) { }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException) { }
    }
}
