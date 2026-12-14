using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record RenameRecovery(int Version, Action<string> Release);
    private RenameRecovery? _renameRecovery;
    private readonly HashSet<string> _pendingRenameCheckouts = new(ProjectWorkspace.PathComparer);
    public bool DetailsPublicationReady => _pendingRenameCheckouts.Count == 0 ||
        !_pendingRenameCheckouts.Contains(InspectorWorkingDirectory);
    private bool DetailsPublicationBlocked => _detailsPublicationPending || !DetailsPublicationReady;

    private void NotifyRenameReadiness()
    {
        OnPropertyChanged(nameof(DetailsPublicationReady));
        OnPropertyChanged(nameof(DetailsCanPush));
        OnPropertyChanged(nameof(DetailsCanInvokePrimaryPublication));
        OnPropertyChanged(nameof(DetailsPushDisabledReason));
        OnPropertyChanged(nameof(CanRenameDetailsLocalBranch));
    }

    private void HoldRenameCheckout(string directory)
    {
        if (_pendingRenameCheckouts.Add(directory)) NotifyRenameReadiness();
    }

    // Only a later, current observation can release the hold. A presentation
    // reset, failed load, old visit or another checkout cannot authorize a push.
    private Action<string>? CaptureRenameRecovery(string root)
    {
        if (!_pendingRenameCheckouts.Contains(root)) return null;
        var project = CurrentProject;
        var thread = ActiveThread?.ThreadId;
        var visit = _composerDraftVisit;
        return branch =>
        {
            if (branch is "" or "HEAD" || DetailsBranchName != branch || IsOrchestrationClosing ||
                !ReferenceEquals(CurrentProject, project) || thread != ActiveThread?.ThreadId ||
                visit != _composerDraftVisit || !ProjectWorkspace.PathComparer.Equals(root, InspectorWorkingDirectory)) return;
            if (_pendingRenameCheckouts.Remove(root)) NotifyRenameReadiness();
        };
    }

    public string DetailsRenameBranchLabel => GitPublicationText("重命名当前分支…", "Rename current branch…");

    public bool CanRenameDetailsLocalBranch => DetailsPublicationReady && IsDetailsGitAvailable && !IsStaticPreview &&
        GitLocalBranchRename.CanRequest(DetailsBranchName, DetailsBranchSearch) &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ProjectMachine.Local.SamePath(project.Location, InspectorWorkingDirectory) &&
        _viewedAgentId is null && (ActiveThread is { } active
            ? !active.IsBorrowedWorktree && active.LocalSideChatParentId is null && active.ImportedConversation is null &&
              IsAvailableLocalThread(active) && _threadUiStates.GetValueOrDefault(active.ThreadId)?.WorktreePath is null
            : IsProjectDraftOpen && ComposerWorktreeOptions?.UsesWorktree != true);

    internal async Task RenameDetailsLocalBranchAsync(string target, Func<string, string, Task<bool>> confirm, Func<bool> ownsView)
    {
        var project = CurrentProject;
        var directory = InspectorWorkingDirectory;
        var branch = DetailsBranchName;
        var thread = ActiveThread?.ThreadId;
        var visit = _composerDraftVisit;
        bool Current() => !IsOrchestrationClosing && ownsView() && ReferenceEquals(CurrentProject, project) &&
            ActiveThread?.ThreadId == thread && _composerDraftVisit == visit &&
            ProjectMachine.Local.SamePath(directory, InspectorWorkingDirectory) &&
            DetailsBranchName == branch && DetailsBranchSearch == target;
        bool MayWrite() => Current() && CanRenameDetailsLocalBranch && !_detailsPublicationPending &&
            !_detailsPullCheckouts.Contains(directory) && PersistentEngine?.ReadManagedWorktree(directory) is null;

        if (!Current() || !_detailsSwitchCheckouts.Add(directory)) return;
        try
        {
            DetailsGitFeedback = "";
            var result = await GitLocalBranchRename.RenameAsync(directory, branch, target, MayWrite,
                CaptureGitBusyCheckouts, confirm, _hostLifetime.Token);
            if (!Current())
            {
                if (result.Status == GitBranchRenameStatus.Uncertain) HoldRenameCheckout(directory);
                return;
            }
            switch (result.Status)
            {
                case GitBranchRenameStatus.Cancelled:
                    return;
                case GitBranchRenameStatus.UnsupportedRefProbe:
                    DetailsGitFeedback = GitPublicationText("当前 Git 不支持 show-ref --exists。请升级 Git 后再重命名。",
                        "This Git does not support show-ref --exists. Upgrade Git before renaming.");
                    break;
                case GitBranchRenameStatus.Collision:
                    DetailsGitFeedback = GitPublicationText($"本地分支“{target}”已存在。", $"Local branch '{target}' already exists.");
                    break;
                case GitBranchRenameStatus.Renamed:
                    ApplyRenameReceipt(branch, target);
                    DetailsGitFeedback = GitPublicationText($"已重命名为“{target}”。", $"Renamed to '{target}'.");
                    break;
                case GitBranchRenameStatus.Uncertain:
                    ApplyRenameReceipt(branch, null);
                    DetailsGitFeedback = GitPublicationText("无法确认重命名结果。请检查本地分支和上游配置。",
                        "Rename outcome unknown. Check the local branches and tracking configuration.");
                    break;
                default:
                    DetailsGitFeedback = GitPublicationText("无法重命名。请检查当前检出和运行中的会话。",
                        "Cannot rename. Check the current checkout and running conversations.");
                    break;
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) DetailsGitFeedback = GitPublicationText("无法确认工作区状态。", "Could not verify the checkout.");
        }
        finally { _detailsSwitchCheckouts.Remove(directory); }
    }

    private void ApplyRenameReceipt(string previous, string? current)
    {
        // Do not launch the generic picker refresh here: on a behind branch that
        // also inspects worktree contents. Invalidate pending old observations.
        if (current is null)
        {
            HoldRenameCheckout(InspectorWorkingDirectory);
            ApplyDetailsPublicationActions(null, false, false);
        }
        ++_detailsRefreshVersion;
        ++_detailsBranchPickerVersion;
        SetSyncedDraft(null);
        CurrentDetailsBranchPullRequest = null;
        _detailsChecksDraftScope = null;
        _allDetailsPullRequests.Clear();
        RebuildVisibleDetailsPullRequests();
        _defaultPublication = null;
        OnPropertyChanged(nameof(DetailsPrimaryPublicationLabel));
        OnPropertyChanged(nameof(DetailsCanInvokePrimaryPublication));
        DetailsTrackingStatusLabel = "";
        DetailsRepositoryDefaultStatusLabel = "";
        DetailsBranchName = current ?? "";
        if (current is null)
        {
            DetailsCompareRefLabel = "";
            DetailsBranches.Clear();
            ShowDetailsLocalBranchOccupancy();
        }
        else
        {
            var index = DetailsBranches.IndexOf(previous);
            DetailsBranches.Remove(previous);
            if (!DetailsBranches.Contains(current)) DetailsBranches.Insert(index < 0 ? DetailsBranches.Count : index, current);
            ShowDetailsLocalBranchOccupancy(InspectorWorkingDirectory, new Dictionary<string, DetailsBranchOccupancy>
                { [current] = DetailsBranchOccupancy.ThisCheckout });
        }
        SetDetailsRemoteBranches(null, []);
        OnPropertyChanged(nameof(VisibleDetailsBranches));
        NotifyDetailsBranchCreation();
    }
}
