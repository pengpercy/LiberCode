using System.Data.Common;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // A native private draft can only be opened/saved from the exact
    // current observed ordinary local PR. This is never a PR action.
    internal sealed record PrPrivateDraftOwner(PullRequestItemViewModel Row,
        InspectorReviewDraftSource Source, ProjectOption Project, ThreadRecord Thread,
        SqliteOrchestrationEngine Store, PrPrivateDraftScope Scope, int Request,
        long Visit, long ViewEpoch, int SelectionVisit);

    internal PrPrivateDraftOwner? CapturePrPrivateDraftOwner(bool requireForeground = true)
    {
        if (IsStaticPreview || IsImportedPreview || IsScheduledWorker || IsOrchestrationClosing ||
            _hostLifetime.IsCancellationRequested || IsViewingNativeAgent || _showingOfflinePullRequestList ||
            requireForeground && !IsConversationWindowForeground || !CanWriteMainConversation ||
            IsOverlayOpen || IsSettingsOpen || IsModelPickerOpen || IsComposerMenuOpen || IsCitationCommentOpen ||
            HasProviderQuestion || HasPendingPreviewAction || IsThreadFindOpen || IsEditingQueuedPrompt || IsBrowsingComposerHistory ||
            IsSavingCurrentComposerQueue || IsAttachmentImporting || IsComposerMediaActive || ComposerImportInProgress() ||
            IsActiveThreadRunning || IsActiveThreadSettling || IsRightPanelMaximized ||
            !IsRightPanelOpen || !IsPullRequestTab || !IsPrSummarySubTab ||
            PersistentEngine is not { } store || CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ActiveThread is not { ImportedConversation: null, LocalSideChatParentId: null, IsBorrowedWorktree: false,
                ForkedFrom: null, IsSettled: false, ImportedOmittedMessageCount: 0, InteractionMode: InteractionMode.Default,
                Status: ThreadStatus.Idle or ThreadStatus.Completed } thread ||
            !CanOwnDraftReview(thread) || _delegations.ListByParent(thread.ThreadId).Any(task => task.IsActive) ||
            !ReferenceEquals(UniqueThreadVisitOwner(thread.ThreadId), thread) ||
            LocalThreadVisit(thread) is not { } visit || visit.ProjectId != project.Id ||
            ComposerContextId != thread.ThreadId || IsSnoozed(thread) ||
            SelectedPullRequest is not { ReviewDraftSource: { } source } row ||
            !OwnsInspectorPullRequest(row, source) || !TryPrSeenHeadScope(row, out var observed) ||
            PrSeenHeadObject(row) is not { } head ||
            !ProjectWorkspace.PathComparer.Equals(visit.Location, observed.Checkout) ||
            !ProjectWorkspace.PathComparer.Equals(visit.Location, source.Directory)) return null;

        var scope = new PrPrivateDraftScope(project.Id, visit.Location, observed.Identity.Repository.Host,
            observed.Identity.Repository.Path, observed.Identity.Number, head);
        return new(row, source, project, thread, store, scope, _workspaceRequest,
            ComposerDraftVisit, _pullRequestNumberViewEpoch, _prLocalCheckoutVisit);
    }

    internal bool OwnsPrPrivateDraft(PrPrivateDraftOwner owner, bool requireForeground = true)
    {
        var current = CapturePrPrivateDraftOwner(requireForeground);
        return current is not null && ReferenceEquals(owner.Row, current.Row) &&
            ReferenceEquals(owner.Source, current.Source) && ReferenceEquals(owner.Project, current.Project) &&
            ReferenceEquals(owner.Thread, current.Thread) && ReferenceEquals(owner.Store, current.Store) &&
            owner.Scope == current.Scope && owner.Request == current.Request && owner.Visit == current.Visit &&
            owner.ViewEpoch == current.ViewEpoch && owner.SelectionVisit == current.SelectionVisit;
    }

    internal PrPrivateDraftReceipt? ReadOwnedPrivatePrDraft(PrPrivateDraftOwner owner)
    {
        if (!OwnsPrPrivateDraft(owner)) return null;
        try
        {
            var draft = owner.Store.ReadPrivatePrDraft(owner.Scope, owner.Thread.ThreadId);
            return OwnsPrPrivateDraft(owner) ? draft : null;
        }
        catch (Exception ex) when (ex is DbException or JsonException) { return null; }
    }

    internal PrPrivateDraftReceipt? TrySaveOwnedPrivatePrDraft(PrPrivateDraftOwner owner,
        PrPrivateDraftReceipt expected, string summary, string commentBody, Func<bool> ownsEditor)
    {
        if (expected.Scope != owner.Scope || !ownsEditor() || !OwnsPrPrivateDraft(owner)) return null;
        try
        {
            // Save is synchronous and explicit; no debounce, background task
            // or captured PR/provider command can re-enter this route.
            return ownsEditor() && OwnsPrPrivateDraft(owner)
                ? owner.Store.TrySavePrivatePrDraft(expected, owner.Thread.ThreadId, summary, commentBody)
                : null;
        }
        catch (Exception ex) when (ex is DbException or JsonException) { return null; }
    }
}
