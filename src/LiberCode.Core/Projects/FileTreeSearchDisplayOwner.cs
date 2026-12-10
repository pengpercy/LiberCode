namespace LiberCode.Core.Projects;

/// <summary>Ownership of the visible search, including a cleared query.</summary>
public sealed class FileTreeSearchDisplayOwner
{
    private long _revision;

    public long Advance() => Interlocked.Increment(ref _revision);

    public bool IsCurrent(long revision) => Volatile.Read(ref _revision) == revision;
}
