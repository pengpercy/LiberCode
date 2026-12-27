using System.Data.Common;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal string? ResolveSidebarThreadCopyPath(ThreadRow row)
    {
        if (IsOrchestrationClosing || IsScheduledWorker || IsImportedPreview || row.CheckoutMissing ||
            _archivedThreads.Contains(row.Thread.ThreadId) ||
            !Threads.Any(thread => ReferenceEquals(thread, row.Thread)) ||
            row.Project.Id != row.Thread.ProjectId || row.Project.IsArchived ||
            !Projects.Any(project => ReferenceEquals(project, row.Project))) return null;
        // Only the explicitly chosen demo keeps its specimen metadata.
        if (IsStaticPreview)
            return row.ShowDemoMetadata ? row.Worktree ?? DemoConversation.Root : null;
        if (row.ShowDemoMetadata || row.Thread.ImportedConversation is not null ||
            row.Thread.LocalSideChatParentId is not null || _delegations.FindByChild(row.Thread.ThreadId) is not null ||
            row.Project.Id == ScratchProjectId || PersistentEngine is not { } store ||
            row.Worktree != _threadUiStates.GetValueOrDefault(row.Thread.ThreadId)?.WorktreePath) return null;

        var host = row.Project.Configuration.RemoteHost;
        // Preserve the existing remote worktree literal only; never acquire a
        // new remote root or probe a remote filesystem to copy a path.
        if (row.Project.IsRemote && row.Worktree is null) return null;
        try
        {
            if (store.ReadSidebarCommittedWorkspacePath(row.Thread.ThreadId, row.Project.Id,
                row.Project.Location, row.Worktree, host) is not { } path) return null;
            if (row.Project.IsRemote) return path;
            // The registered local directory is copied literally, never
            // guessed from the current conversation, current directory or demo.
            return Path.IsPathFullyQualified(path) && !WorkspaceFolderPaste.IsNetwork(path) &&
                Directory.Exists(path) ? path : null;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException) { return null; }
    }
}
