namespace LiberCode.Core.Git;

public enum GitWorkspaceDiffCompletionMode { Unchanged, AppendFiles }

public sealed record GitWorkspaceDiffStart(GitWorkspaceFileDiffSnapshot Tracked, GitWorkspaceDiffCompletion? CompletionToken);

// An in-process capability for one exact tracked frame, not a cached repository ID.
// The owner which began this scan is responsible for cancelling on navigation.
public sealed class GitWorkspaceDiffCompletion
{
    private Func<bool, CancellationToken, Task<GitWorkspaceFileDiffSnapshot>>? _complete;

    internal GitWorkspaceDiffCompletion(Func<bool, CancellationToken, Task<GitWorkspaceFileDiffSnapshot>> complete) =>
        _complete = complete;

    public Task<GitWorkspaceFileDiffSnapshot> CompleteAsync(bool completionDelta, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var complete = Interlocked.Exchange(ref _complete, null);
        return complete is null
            ? Task.FromResult<GitWorkspaceFileDiffSnapshot>(new([], false) { IsAvailable = false })
            : complete(completionDelta, token);
    }
}
