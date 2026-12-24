using System.Buffers;
using System.Globalization;
using System.Text;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Passive context while an existing local Details refresh is outstanding.
    // Never publish this persisted spelling as the actual checkout or use it
    // to enable branch actions.
    private sealed record DetailsSavedBranchPending(DetailsRefreshOwner Owner, int Version, string Branch);
    private DetailsSavedBranchPending? _detailsSavedBranchPending;

    public string DetailsSavedBranchPendingLabel =>
        _detailsSavedBranchPending is { } pending && OwnsDetailsSavedBranchPending(pending)
            ? string.Format(CultureInfo.CurrentCulture, UiText.T("已保存分支：{0} · 正在读取检出状态…"), pending.Branch)
            : "";

    public bool HasDetailsSavedBranchPending => DetailsSavedBranchPendingLabel.Length != 0;
    public bool ShowsDetailsGitSection => IsDetailsGitAvailable || HasDetailsSavedBranchPending;

    private string? SavedOrdinaryDetailsBranch(DetailsRefreshOwner owner)
    {
        if (IsStaticPreview || IsImportedPreview || IsViewingNativeAgent || IsOrchestrationClosing ||
            ActiveThread is not { IsBorrowedWorktree: false, LocalSideChatParentId: null, ImportedConversation: null } thread ||
            owner.ThreadId != thread.ThreadId || owner.Visit != ComposerDraftVisit ||
            _archivedThreads.Contains(thread.ThreadId) || _delegations.FindByChild(thread.ThreadId) is not null ||
            CurrentProject is not { IsRemote: false, IsArchived: false, Location.Length: > 0 } project ||
            owner.ProjectId != project.Id || thread.ProjectId != project.Id ||
            !ProjectWorkspace.PathComparer.Equals(owner.Checkout, project.Location) ||
            !ProjectWorkspace.PathComparer.Equals(owner.Checkout, InspectorWorkingDirectory) ||
            !ProjectWorkspace.PathComparer.Equals(owner.Checkout, _detailsGitFeedbackCheckout) ||
            _threadUiStates.GetValueOrDefault(thread.ThreadId) is not { IsArchived: false, WorktreePath: null, Branch: { Length: > 0 and <= 200 } branch } ||
            !IsLiteralSavedBranchDisplay(branch))
            return null;
        return branch;
    }

    private static bool IsLiteralSavedBranchDisplay(string branch)
    {
        // Fail closed for ambiguous stored spelling, not just per-UTF16-unit
        // control checks. Do not normalize a branch or infer a current ref.
        if (branch == "HEAD" || !NewThreadDraftPreferences.IsSafeBaseBranch(branch)) return false;
        var remaining = branch.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                rune.Value == 0xfffd ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
            remaining = remaining[consumed..];
        }
        return true;
    }

    private bool OwnsDetailsSavedBranchPending(DetailsSavedBranchPending pending) =>
        !IsDetailsGitAvailable && pending.Version == _detailsRefreshVersion &&
        string.Equals(SavedOrdinaryDetailsBranch(pending.Owner), pending.Branch, StringComparison.Ordinal);

    private void BeginDetailsSavedBranchPending(DetailsRefreshOwner owner, int version) =>
        SetDetailsSavedBranchPending(!IsDetailsGitAvailable && version == _detailsRefreshVersion &&
            SavedOrdinaryDetailsBranch(owner) is { } branch ? new(owner, version, branch) : null);

    private void RetireDetailsSavedBranchPendingIfStale()
    {
        if (_detailsSavedBranchPending is { } pending && !OwnsDetailsSavedBranchPending(pending))
            SetDetailsSavedBranchPending(null);
    }

    private void ClearDetailsSavedBranchPending() => SetDetailsSavedBranchPending(null);

    private void FinishDetailsSavedBranchPending(int version, DetailsRefreshOwner? owner = null)
    {
        // The existing refresh queue coalesces same-owner requests and can
        // terminate an older local read after a peer is already waiting.
        if (_detailsSavedBranchPending is { } pending && pending.Version == version &&
            (owner is null || ReferenceEquals(owner, pending.Owner)))
            SetDetailsSavedBranchPending(null);
    }

    private void SetDetailsSavedBranchPending(DetailsSavedBranchPending? pending)
    {
        if (Equals(_detailsSavedBranchPending, pending)) return;
        _detailsSavedBranchPending = pending;
        OnPropertyChanged(nameof(DetailsSavedBranchPendingLabel));
        OnPropertyChanged(nameof(HasDetailsSavedBranchPending));
        OnPropertyChanged(nameof(ShowsDetailsGitSection));
    }
}
