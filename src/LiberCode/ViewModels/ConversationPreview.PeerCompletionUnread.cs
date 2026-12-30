using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Window-local display provenance only. Never a visit timestamp, persisted
    // unread attribute, provider operation or new route/permission.
    private sealed record PeerCompletionUnreadOwner(ThreadVisit Source, ProjectOption Project,
        ProjectConfiguration Configuration, ProviderInstanceInfo Provider, string RunId);

    private bool CanObserveOrdinaryPeerCompletion =>
        IsConversationWindowForeground && !IsStaticPreview && !IsImportedPreview &&
        !IsScheduledWorker && !IsOrchestrationClosing && !IsViewingNativeAgent &&
        !IsSettingsOpen && !IsOverlayOpen && !IsRightPanelMaximized &&
        !(IsRightPanelOpen && IsSideThreadTab);

    private PeerCompletionUnreadOwner? CapturePeerCompletionUnreadOwner(ThreadRecord thread,
        ChatTurnRecord live, ComposerSubmission submission, string directory)
    {
        // Only the existing explicit ordinary direct main-composer send and its
        // actual local launch may create this transient presentation receipt.
        if (!CanObserveOrdinaryPeerCompletion || PersistentEngine is null ||
            submission is not { DirectComposerViewportOrigin: true, IsAgentWake: false,
                ThreadDelivery: null, ComposerQueueId: null, ReplyTo: null, FreshContextRequested: false,
                ScheduledPrompt: null, IsUnattendedSchedule: false, IsWebhookSchedule: false,
                ExplicitClaudeCompactionOffer: null, ManualCodexResume: null, UsageLimitRecovery: null,
                AcpCompactIntent: null, AcpBusyRetryIntent: null, ReviewSnapshot: null, CodexGoal: null,
                ParkedQueueEdit: null, SuppressAutomaticContinuation: false, SuppressAutomaticWorkspaceRestore: false,
                RequiredLocalCheckout: null, ConfirmUnattendedAdmission: null } ||
            submission.Attachments.Count != 0 || submission.PreparedAttachments is { Count: > 0 } ||
            thread is not { ForkedFrom: null, IsSettled: false, InteractionMode: InteractionMode.Default } ||
            ActiveThread?.ThreadId != thread.ThreadId ||
            LocalThreadVisit(thread) is not { } source || directory != source.Location ||
            UniqueThreadVisitProject(source.ProjectId) is not { } project ||
            !ReferenceEquals(CurrentProject, project) ||
            live.Execution is not { Selection: var selection } ||
            Providers.Where(candidate => candidate.InstanceId == selection.InstanceId && candidate.Driver == selection.Driver)
                .Take(2).ToArray() is not [var provider] ||
            !string.IsNullOrEmpty(provider.Configuration?.RemoteHost))
            return null;
        return new(source, project, project.Configuration, provider, live.TurnId);
    }

    private void NotePeerCompletionUnread(PeerCompletionUnreadOwner owner, ChatTurnRecord persisted)
    {
        // Caller has already confirmed the exact running owner, successful
        // durable local settlement and provider completion, with no cancellation.
        // A peer visit must remain a different ordinary local conversation in
        // the same exact registered project; no side/hidden/remote route fallback.
        if (!CanObserveOrdinaryPeerCompletion ||
            persisted.Execution is not { Started: true, Status: ThreadStatus.Completed, ProviderCompletedAt: not null,
                IsAgentWake: false, DeliveryRunId: null, ComposerQueueId: null, ScheduledPrompt: null } execution ||
            execution.ApplicationRunId != owner.RunId || execution.NativeSteerMessages is { Count: > 0 } ||
            execution.NativeFollowUps is { Count: > 0 } || execution.DeliveredTaskIds is { Count: > 0 } ||
            execution.Selection.InstanceId != owner.Provider.InstanceId || execution.Selection.Driver != owner.Provider.Driver ||
            Providers.Where(candidate => candidate.InstanceId == execution.Selection.InstanceId && candidate.Driver == execution.Selection.Driver)
                .Take(2).ToArray() is not [var provider] || !ReferenceEquals(provider, owner.Provider) ||
            !ReferenceEquals(UniqueThreadVisitProject(owner.Source.ProjectId), owner.Project) ||
            !ReferenceEquals(owner.Project.Configuration, owner.Configuration) ||
            !ReferenceEquals(CurrentProject, owner.Project) ||
            ActiveThread is not { ForkedFrom: null, IsSettled: false, InteractionMode: InteractionMode.Default } peer ||
            peer.ThreadId == owner.Source.ThreadId ||
            !ReferenceEquals(UniqueThreadVisitOwner(peer.ThreadId), peer) ||
            LocalThreadVisit(peer) is not { } visit || visit.ProjectId != owner.Source.ProjectId ||
            visit.Location != owner.Source.Location ||
            UniqueThreadVisitOwner(owner.Source.ThreadId) is not { ForkedFrom: null, IsSettled: false,
                InteractionMode: InteractionMode.Default, Status: ThreadStatus.Running } source ||
            LocalThreadVisit(source) != owner.Source ||
            source.Turns.LastOrDefault() is not { Execution.Selection: var liveSelection } live ||
            live.TurnId != owner.RunId || liveSelection != execution.Selection ||
            source.Turns.Count(turn => turn.TurnId == owner.RunId) != 1 ||
            IsSnoozed(source) || _delegations.ListByParent(source.ThreadId).Any(task => task.IsActive) ||
            _pendingActions.ContainsKey(source.ThreadId) ||
            _providerQuestions.GetValueOrDefault(source.ThreadId)?.Request.IsPending == true ||
            _queues.GetValueOrDefault(source.ThreadId) is { Count: > 0 })
            return;

        // Do not create/replace the selected-hidden completion's auto-visit
        // marker, nor disturb an explicit manual mark. The existing next
        // sidebar publication paints this bit; explicit selection clears it.
        _unreadThreads.Add(source.ThreadId);
    }
}
