using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Git;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record BorrowWorktreeOffer(int Visit, long DraftVisit, string? SourceThread, ProjectOption Project,
        string SourceDirectory, PullRequestItemViewModel Row, GitHubLocalPullRequestBranch Evidence, GitExistingPullRequestWorktree Worktree);

    private BorrowWorktreeOffer? _borrowWorktreeOffer;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBorrowExistingWorktreeOffer))]
    private string _borrowExistingWorktreePath = "";
    public bool HasBorrowExistingWorktreeOffer => BorrowExistingWorktreePath.Length != 0;

    [RelayCommand]
    private void CancelBorrowExistingWorktree()
    {
        _borrowWorktreeOffer = null;
        BorrowExistingWorktreePath = "";
    }

    private async Task<bool> TryOfferBorrowExistingWorktreeAsync(PullRequestItemViewModel row,
        GitHubLocalPullRequestBranch evidence, ProjectOption project, string directory,
        Func<bool> stillOwns, CancellationToken token)
    {
        if (PersistentEngine is null || evidence.Branch.StartsWith("libercode/session-", StringComparison.Ordinal)) return false;
        var entries = await _gitWorkspace.ListWorktreesAsync(evidence.Checkout, token);
        if (!stillOwns()) return false;
        var proposed = entries.Where(item => item.Branch == evidence.Branch && item.Path.Length > 0 &&
            !ProjectMachine.Local.SamePath(item.Path, evidence.Checkout)).Take(2).ToArray();
        if (proposed is not [var target] || ProjectMachine.Local.Contains(ManagedWorktreeDirectory, target.Path))
            return false;
        var candidate = await _gitWorkspace.InspectExistingPullRequestWorktreeAsync(evidence.Checkout, target.Path,
            evidence.Branch, evidence.HeadObject, token);
        if (!stillOwns() || candidate is null || ProjectMachine.Local.Contains(ManagedWorktreeDirectory, candidate.Path)) return false;
        _borrowWorktreeOffer = new(_prLocalCheckoutVisit, _composerDraftVisit, ActiveThread?.ThreadId, project, directory,
            row, evidence, candidate);
        BorrowExistingWorktreePath = candidate.Path;
        return true;
    }

    [RelayCommand]
    private async Task ConfirmBorrowExistingWorktreeAsync()
    {
        if (_borrowWorktreeOffer is not { } offer || PersistentEngine is not { } store) return;
        CancelBorrowExistingWorktree();
        var token = _hostLifetime.Token;
        bool StillOwns() => !token.IsCancellationRequested && offer.Visit == _prLocalCheckoutVisit &&
            offer.DraftVisit == _composerDraftVisit && offer.SourceThread == ActiveThread?.ThreadId &&
            ReferenceEquals(CurrentProject, offer.Project) && !offer.Project.IsArchived && !offer.Project.IsRemote &&
            ProjectMachine.Local.SamePath(offer.SourceDirectory, InspectorWorkingDirectory) && IsRightPanelOpen &&
            IsPullRequestTab && CanOpenSelectedLocalPullRequestBranch(offer.Row);

        try
        {
            if (!StillOwns() || (CurrentSelection() ?? ActiveThread?.Selection) is not { } selection ||
                IsInspectorTextEditing && ActiveInspectorFile is not null) return;
            var bound = await _inspectorGitHub.ReadBoundLocalPullRequestBranchAsync(offer.SourceDirectory, offer.Row.Model, token);
            if (!StillOwns()) return;
            GitExistingPullRequestWorktree? observed = null;
            if (ReferenceEquals(bound, offer.Evidence))
            {
                var entries = await _gitWorkspace.ListWorktreesAsync(offer.Evidence.Checkout, token);
                var candidates = entries.Where(item => item.Branch == offer.Evidence.Branch && item.Path.Length > 0 &&
                    !ProjectMachine.Local.SamePath(item.Path, offer.Evidence.Checkout)).Take(2).ToArray();
                if (StillOwns() && candidates is [var only] && ProjectMachine.Local.SamePath(only.Path, offer.Worktree.Path))
                    observed = await _gitWorkspace.InspectExistingPullRequestWorktreeAsync(offer.Evidence.Checkout, offer.Worktree.Path,
                        offer.Evidence.Branch, offer.Evidence.HeadObject, token);
            }
            if (!StillOwns()) return;
            if (observed != offer.Worktree || (CurrentSelection() ?? ActiveThread?.Selection) != selection ||
                ProjectMachine.Local.Contains(ManagedWorktreeDirectory, offer.Worktree.Path) ||
                IsInspectorTextEditing && ActiveInspectorFile is not null)
            {
                PullRequestLocalCheckoutStatus = UiText.T("工作树或拉取请求已变化，请重新确认。");
                return;
            }

            // One local write transaction binds the conversation and user-owned
            // checkout. No workspace setup, Git mutation, or provider launch.
            var borrowed = store.TryBorrowRegisteredWorktree(offer.Project.Id, offer.Project.Name, offer.Project.Location,
                offer.Row.Model.Title, selection, offer.Worktree.Path, offer.Worktree.Branch);
            if (borrowed is null || store.GetThread(borrowed.Thread.ThreadId) is not { } durable ||
                durable.ProjectId != offer.Project.Id ||
                store.ReadThreadUiStates().GetValueOrDefault(borrowed.Thread.ThreadId) is not
                    { IsArchived: false, WorktreePath: { } path } state || state.Branch != offer.Worktree.Branch ||
                !ProjectMachine.Local.SamePath(path, offer.Worktree.Path))
            {
                if (StillOwns()) PullRequestLocalCheckoutStatus = UiText.T("无法确认现有工作树的会话归属。未变更文件。");
                return;
            }
            _threadUiStates[durable.ThreadId] = state;
            var thread = Threads.FirstOrDefault(candidate => candidate.ThreadId == durable.ThreadId);
            if (thread is null) Threads.Insert(0, thread = durable);
            if (!StillOwns()) return;
            var chosen = thread;
            if (!await SelectWorkspaceDestinationAfterDraftAsync(() => ActiveThread?.ThreadId == chosen.ThreadId, () =>
                {
                    if (!StillOwns()) return false;
                    SelectThread(chosen, fromSidebar: false);
                    return ActiveThread?.ThreadId == chosen.ThreadId;
                })) return;
            if (ActiveThread?.ThreadId != chosen.ThreadId) return;
            var status = UiText.T(offer.Worktree.IsOnPullRequestHead
                ? "已打开现有工作树。"
                : "已打开现有工作树；保留了不同于拉取请求的提交和本地修改。");
            PullRequestLocalCheckoutStatus = status;
            AttachmentFeedback = status;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            System.ComponentModel.Win32Exception or System.Data.Common.DbException)
        {
            if (StillOwns()) PullRequestLocalCheckoutStatus = UiText.T("无法确认现有工作树的会话归属。未变更文件。");
        }
    }
}
