namespace LiberCode.Core.Projects;

/// <summary>Immutable target observed before startup; never silently redirected after waiting.</summary>
public sealed record ThreadWorkspaceTarget(string ThreadId, string ProjectId, string? Host, string? Path, bool IsWorktree,
    string? ProjectRoot = null)
{
    public static ThreadWorkspaceTarget Resolve(string threadId, string projectId, bool registeredProject,
        string? host, string? projectPath, string? worktreePath, string? delegatedPath, string designatedLocalRoot)
    {
        var destination = delegatedPath ?? worktreePath ?? projectPath;
        var usesWorktree = worktreePath is not null && (delegatedPath is null || delegatedPath == worktreePath);
        // Only the explicit project-less/default-local identity has a designated
        // root. A removed named project must never inherit the process directory.
        var isProjectless = projectId.Length == 0 && string.IsNullOrEmpty(host);
        var isDesignatedLocal = string.IsNullOrEmpty(host) && delegatedPath is null && worktreePath is null &&
            (isProjectless || registeredProject && projectId == "default-workspace");
        if (string.IsNullOrWhiteSpace(destination) && isDesignatedLocal) destination = designatedLocalRoot;
        if ((!registeredProject && !isProjectless) || string.IsNullOrWhiteSpace(destination) ||
            (string.IsNullOrEmpty(host) ? !System.IO.Path.IsPathFullyQualified(destination) : !destination.StartsWith('/')))
            destination = null;
        return new(threadId, projectId, string.IsNullOrEmpty(host) ? null : host, destination, usesWorktree, projectPath);
    }

    public bool AllowsManagedWorktree(ManagedProjectWorktree workspace) =>
        IsWorktree && Path is not null && string.Equals(Host, workspace.Host, StringComparison.Ordinal) &&
        string.Equals(Path, workspace.ProjectPath, StringComparison.Ordinal);

    public bool CanContinueAt(ThreadWorkspaceTarget current) => Path is not null && this == current;
}

public enum ThreadWorkspacePhase
{
    Unknown, Checking, Restoring, Setup, Unavailable, WorktreeMissing, WorktreeRecoverable, RecoveryFailed
}

public static class ThreadWorkspaceReadiness
{
    public static ThreadWorkspacePhase Observe(ThreadWorkspaceTarget target, bool? directoryPresent, bool managed)
    {
        if (target.Path is null) return ThreadWorkspacePhase.Unavailable;
        if (directoryPresent is null or true) return ThreadWorkspacePhase.Unknown;
        if (!target.IsWorktree) return ThreadWorkspacePhase.Unavailable;
        return managed ? ThreadWorkspacePhase.WorktreeRecoverable : ThreadWorkspacePhase.WorktreeMissing;
    }
}
