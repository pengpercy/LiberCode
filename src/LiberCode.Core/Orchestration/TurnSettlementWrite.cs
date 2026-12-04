using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Orchestration;

/// <summary>Finishes an already confirmed provider result without repeating provider work.</summary>
public static class TurnSettlementWrite
{
    public static Task<T> PersistAsync<T>(Func<T> appendTurn, bool providerConfirmed) => Task.Run(async () =>
    {
        try { return appendTurn(); }
        catch (SqliteException exception) when (providerConfirmed && exception.SqliteErrorCode is 5 or 6)
        {
            // SQLite BUSY/LOCKED do not acknowledge a commit. The synchronous
            // writer has disposed its uncommitted transaction before returning
            // the exception. Retry the same captured write exactly once.
            await Task.Delay(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            return appendTurn();
        }
    });
}
