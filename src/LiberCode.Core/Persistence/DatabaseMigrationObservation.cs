namespace LiberCode.Core.Persistence;

public enum DatabaseMigrationStage { Started, Step, Committed, Failed }

/// <summary>Schema work by transaction phase; intentionally contains no SQL, path, or workspace data.</summary>
public readonly record struct DatabaseMigrationObservation
{
    internal DatabaseMigrationObservation(DatabaseMigrationStage stage, int? current = null, int? total = null)
    {
        Stage = stage;
        Current = current;
        Total = total;
    }

    public DatabaseMigrationStage Stage { get; }
    public int? Current { get; }
    public int? Total { get; }

    public string DiagnosticCode => Stage switch
    {
        DatabaseMigrationStage.Started => "database.migration.started",
        DatabaseMigrationStage.Step => FormattableString.Invariant($"database.migration.step-of-{Total}"),
        DatabaseMigrationStage.Committed => "database.migration.committed",
        DatabaseMigrationStage.Failed => "database.migration.failed",
        _ => throw new InvalidOperationException(),
    };
}
