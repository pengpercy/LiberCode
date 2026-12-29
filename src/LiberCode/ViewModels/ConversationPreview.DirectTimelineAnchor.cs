using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

// A transient presentation receipt, not a persisted send or provider capability.
internal sealed record LocalDirectFollowUpAnchor(string ThreadId, string ProjectId, string TurnId, string PriorTurnId);

public sealed partial class ChatTurnViewModel
{
    internal LocalDirectFollowUpAnchor? DirectFollowUpAnchor { get; init; }

    private static bool OrdinaryHistoryOwner(ThreadRecord thread) =>
        thread is { ForkedFrom: null, ImportedConversation: null, LocalSideChatParentId: null, IsBorrowedWorktree: false };

    private static bool PriorStartedOrdinaryRoot(ChatTurnRecord turn) =>
        !turn.IsInherited && !string.IsNullOrWhiteSpace(turn.UserMessage) &&
        turn.Execution is { Started: true, IsAgentWake: false, DeliveryRunId: null, SenderThreadId: null,
            ScheduledPrompt: null, UsageLimitRecoveryOf: null };

    private static bool DirectPromptRecord(ChatTurnRecord turn) =>
        !turn.IsInherited && !string.IsNullOrWhiteSpace(turn.UserMessage) &&
        (turn.Attachments is null or { Count: 0 }) && turn.ReplyTo is null &&
        turn.Execution is { IsAgentWake: false, DeliveryRunId: null, SenderThreadId: null,
            ComposerQueueId: null, ScheduledPrompt: null, UsageLimitRecoveryOf: null, UserMessageAt: not null };

    internal static LocalDirectFollowUpAnchor? CaptureDirectFollowUpAnchor(ThreadRecord thread, ThreadRecord? durable,
        ChatTurnRecord current, ComposerSubmission submission)
    {
        // The fresh-context and recovery intents have not necessarily been
        // projected to TurnExecutionInfo when the live row first appears.
        // Capture the ordinary direct user origin here, not by guessing
        // later from a provisional execution or a visible history page.
        if (durable is null || durable.ThreadId != thread.ThreadId || durable.ProjectId != thread.ProjectId ||
            !OrdinaryHistoryOwner(thread) || !OrdinaryHistoryOwner(durable) ||
            thread.InteractionMode != InteractionMode.Default || durable.InteractionMode != InteractionMode.Default ||
            !DirectPromptRecord(current) || current.Execution is not { Started: false } execution ||
            execution.Selection.InstanceId != submission.ProviderId ||
            current.UserMessage != submission.Text || submission.Attachments.Count != 0 ||
            // SnapshotComposer includes the available capability catalog;
            // that is not a selected slash/skill command. Refuse any possible
            // command syntax in this text-only ordinary presentation slice.
            submission.Text.TrimStart().StartsWith("/", StringComparison.Ordinal) ||
            submission.Text.Any(ch => char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.CurrencySymbol) ||
            submission.PreparedAttachments is { Count: > 0 } ||
            submission is not { DirectComposerViewportOrigin: true, IsAgentWake: false, ThreadDelivery: null, ComposerQueueId: null, ReplyTo: null,
                RuntimeCeiling: not null, InteractionCeiling: InteractionMode.Default, FreshContextRequested: false, ManualCodexResume: null,
                ExplicitClaudeCompactionOffer: null, SuppressAutomaticContinuation: false,
                SuppressAutomaticWorkspaceRestore: false, RequiredLocalCheckout: null, ScheduledPrompt: null,
                ParkedQueueEdit: null, AcpCompactIntent: null, AcpBusyRetryIntent: null, IsUnattendedSchedule: false,
                IsWebhookSchedule: false, UsageLimitRecovery: null, ConfirmUnattendedAdmission: null,
                ReviewSnapshot: null, CodexGoal: null })
            return null;

        var prior = durable.Turns.LastOrDefault(turn => turn.TurnId != current.TurnId && PriorStartedOrdinaryRoot(turn));
        if (prior is null || durable.Turns.Count(turn => turn.TurnId == prior.TurnId) != 1) return null;
        return new(thread.ThreadId, thread.ProjectId, current.TurnId, prior.TurnId);
    }

    internal bool OwnsDirectFollowUpAnchor(ThreadRecord active) =>
        DirectFollowUpAnchor is { } receipt && IsLive && !IsReadOnlyConversation &&
        OrdinaryHistoryOwner(active) && active.InteractionMode == InteractionMode.Default && active.ThreadId == receipt.ThreadId && active.ProjectId == receipt.ProjectId &&
        Record.TurnId == receipt.TurnId && DirectPromptRecord(Record) &&
        Record.Execution?.FreshContext != true &&
        active.Turns.Count(turn => turn.TurnId == receipt.PriorTurnId) == 1 &&
        active.Turns.Any(turn => turn.TurnId == receipt.PriorTurnId && PriorStartedOrdinaryRoot(turn));
}

public sealed partial class MainWindowViewModel
{
    // Exactly the existing explicit main-composer send preparation. The new
    // transient flag distinguishes that single-model route from generic
    // snapshots used by retries, side chats and background submissions.
    internal ComposerSubmission PrepareDirectComposerViewportSubmission(ComposerSubmission snapshot, CodexGoalCommand? goal, bool ordinaryDirect) =>
        snapshot with
        {
            FreshContextRequested = HasFreshComposerContext, CodexGoal = goal,
            SuppressAutomaticContinuation = goal is not null,
            DirectComposerViewportOrigin = ordinaryDirect && !IsMultiModel
        };

    // This is the same native live row presentation constructed immediately
    // before a provider run. No execution, persistence or route state changes.
    internal ChatTurnViewModel CreateProviderTimelinePresentation(ChatTurnRecord turn, ThreadRecord thread,
        ThreadRecord? durable, ComposerSubmission submission, bool delegated) =>
        new(turn, ComposerAttachmentRoot)
        {
            ParagraphResponseStreaming = Settings.ParagraphResponseStreaming && !delegated &&
                PersistentEngine is not null && !IsScheduledWorker && !IsViewingNativeAgent &&
                OwnsLocalQueuedTimeline && ActiveThread?.ThreadId == thread.ThreadId && ExactLocalDirectTimelineProvider(turn),
            IsLive = true, HideSuccessfulTools = Settings.HideSuccessfulTools,
            ExpectsAttachments = submission.Attachments.Count > 0, ConversationProviders = Providers,
            DirectFollowUpAnchor = !delegated && PersistentEngine is not null && !IsScheduledWorker &&
                !IsViewingNativeAgent && OwnsLocalQueuedTimeline && ActiveThread?.ThreadId == thread.ThreadId &&
                ExactLocalDirectTimelineProvider(turn)
                ? ChatTurnViewModel.CaptureDirectFollowUpAnchor(thread, durable, turn, submission) : null
        };

    private bool ExactLocalDirectTimelineProvider(ChatTurnRecord turn) =>
        turn.Execution is { Selection: var selection } &&
        Providers.Where(candidate => candidate.InstanceId == selection.InstanceId && candidate.Driver == selection.Driver)
            .Take(2).ToArray() is [var registered] &&
        string.IsNullOrEmpty(registered.Configuration?.RemoteHost);

    // The local project can admit a provisional row before the provider
    // route is resolved. Recheck only the already-present registration at
    // paint time; missing, ambiguous or SSH registrations keep old layout.
    internal bool OwnsLocalDirectFollowUpTimeline(ChatTurnViewModel model) =>
        !IsViewingNativeAgent && OwnsLocalQueuedTimeline && ActiveThread is { } thread &&
        ExactLocalDirectTimelineProvider(model.Record) && model.OwnsDirectFollowUpAnchor(thread);
}
