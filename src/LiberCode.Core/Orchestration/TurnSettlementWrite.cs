using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Orchestration;

/// <summary>Finishes an already confirmed provider result without repeating provider work.</summary>
public static class TurnSettlementWrite
{
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    public static Task<T> PersistAsync<T>(Func<T> appendTurn, bool providerConfirmed) => Task.Run(async () =>
    {
        try { return appendTurn(); }
        catch (SqliteException exception) when (providerConfirmed && exception.SqliteErrorCode is SqliteBusy or SqliteLocked)
        {
            // SQLite BUSY/LOCKED do not acknowledge a commit. The synchronous
            // writer has disposed its uncommitted transaction before returning
            // the exception. Retry the same captured write exactly once.
            await Task.Delay(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            return appendTurn();
        }
    });
}
