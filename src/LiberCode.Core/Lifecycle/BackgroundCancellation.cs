namespace LiberCode.Core.Lifecycle;

/// <summary>Runs every cancellation callback without letting callback faults abort owner shutdown.</summary>
public static class BackgroundCancellation
{
    /// <summary>
    /// Returns only the count of underlying callback failures; the caller can
    /// record a fixed diagnostic without logging exception text or paths.
    /// The caller owns the source and keeps it alive through cancellation.
    /// </summary>
    public static int Request(CancellationTokenSource ownedSource)
    {
        try
        {
            ownedSource.Cancel(throwOnFirstException: false);
            return 0;
        }
        catch (AggregateException errors)
        {
            return errors.Flatten().InnerExceptions.Count;
        }
    }
}
