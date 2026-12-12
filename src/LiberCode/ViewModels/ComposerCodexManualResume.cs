using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

internal sealed record ComposerCodexManualResume(CodexManualResumeAnchor Anchor, long DraftVisit);

public sealed partial class MainWindowViewModel
{
    public bool OffersCodexManualResume => !IsStaticPreview && !HasFreshComposerContext && ActiveThread?.Turns.LastOrDefault() is
        { IsInherited: false, Execution: { } execution } && IsOwnedCodexResumeCandidate(execution);

    private static bool IsOwnedCodexResumeCandidate(TurnExecutionInfo execution) =>
        execution is { Selection.Driver: ProviderDriverKind.Codex, Started: true, NativeSessionConfirmed: true } &&
        (execution is { Status: ThreadStatus.Completed, ProviderCompletedAt: not null } ||
            execution.Status == ThreadStatus.Interrupted &&
            ProviderSessionCheckpoint.IsNativeSessionId(execution.CodexUserStoppedNativeTurnId));

    [RelayCommand]
    private async Task ContinueNativeCodexConversation()
    {
        if (!OffersCodexManualResume || ActiveThread is not { } thread || IsRunning(thread) ||
            _liveRuns.ContainsKey(thread.ThreadId) || _simulatedRuns.ContainsKey(thread.ThreadId) ||
            CurrentSelection() is not { } selection || !ManualResumeComposerIsClear(thread.ThreadId) ||
            _engine.GetThread(thread.ThreadId) is not { } committed ||
            ReadManualResumeAnchor(committed, selection) is not { } anchor)
        {
            AttachmentFeedback = UiText.T("无法继续原 Codex 会话。请确认会话可续接，且没有未发送的草稿、附件或排队消息。");
            return;
        }
        if (IsProjectProviderDisabled(thread.ProjectId, selection.InstanceId))
        {
            AttachmentFeedback = ProjectProviderDisabledFeedback(selection.InstanceId);
            return;
        }
        var intent = new ComposerCodexManualResume(anchor, _composerDraftVisit);
        var submission = new ComposerSubmission("", [], selection.InstanceId, [],
            RuntimeCeiling: anchor.RuntimeMode, InteractionCeiling: anchor.InteractionMode)
        {
            ManualCodexResume = intent,
            SuppressAutomaticContinuation = true,
            SuppressAutomaticWorkspaceRestore = true
        };
        await RunProviderTurnsAsync(thread, submission, [selection]);
    }

    private bool ManualResumeComposerIsClear(string threadId) =>
        !IsStaticPreview && !IsScheduledWorker && !IsOrchestrationClosing && CanWriteMainConversation &&
        ActiveThread?.ThreadId == threadId && !_archivedThreads.Contains(threadId) &&
        !IsActiveThreadSettling && !IsMultiModel && !HasFreshComposerContext && !HasProviderQuestion &&
        !HasPendingPreviewAction && !IsSavingCurrentComposerQueue && !ComposerImportInProgress() &&
        !HasRunningAgentChildren(threadId) && (!_queues.TryGetValue(threadId, out var queue) || queue.Count == 0) &&
        string.IsNullOrWhiteSpace(ComposerText) && Attachments.Count == 0 && ReplyDraft is null;

    private static CodexManualResumeAnchor? ReadManualResumeAnchor(ThreadRecord thread, ModelSelection selection)
    {
        // A transcript import, a preparation record, or an interrupted attempt
        // alone cannot prove that this application owned a native Codex turn.
        if (selection.Driver != ProviderDriverKind.Codex ||
            thread.Turns.LastOrDefault() is not
            {
                IsInherited: false, Execution: { } execution
            } || !IsOwnedCodexResumeCandidate(execution) || execution.Selection != selection || execution.SessionScope is not { Length: > 0 } scope ||
            execution.SessionId is not { } session || !ProviderSessionCheckpoint.IsNativeSessionId(session) ||
            execution.ApplicationRunId is not { } applicationRun ||
            !Guid.TryParseExact(applicationRun, "N", out var runId) || runId == Guid.Empty)
            return null;
        // Persisted rows have their own ID. Only the application's original run
        // receipt proves we owned the settled turn on this native endpoint.
        return new(thread.ThreadId, session, scope, applicationRun, selection, thread.RuntimeMode, thread.InteractionMode);
    }
}
