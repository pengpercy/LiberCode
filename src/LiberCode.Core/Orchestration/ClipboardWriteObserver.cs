namespace LiberCode.Core.Orchestration;

/// <summary>Owned by one view's UI thread. Observers see intent only, never clipboard data.</summary>
public sealed class ClipboardWriteObserver
{
    public event Action? Starting;

    public void NotifyStart() => Starting?.Invoke();

    public async Task<bool> TryCopyTextAsync(string text, Func<string, Task> write)
    {
        // Even a denied new write supersedes a pending read: don't silently
        // put the previous selection on the clipboard when this one failed.
        NotifyStart();
        try
        {
            await write(text).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or
            UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or OperationCanceledException)
        {
            return false;
        }
    }
}
