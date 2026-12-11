using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

internal sealed record AcpCompactComposerIntent(string ThreadId, long Visit, ModelSelection Selection,
    string RawText, ComposerDraftWriteGuard DraftBaseline)
{
    internal bool Settled { get; set; }
}

internal sealed record AcpManualBusyRetryIntent(string ThreadId, long Visit, ModelSelection Selection);

public sealed partial class MainWindowViewModel
{
    private async Task SendNativeAcpCompactAsync(string? action, string rawText)
    {
        if (action is not null || ActiveThread is not { } owner || PersistentEngine is not { } store ||
            CurrentSelection() is not { Driver: ProviderDriverKind.AcpRegistry } selection ||
            !CanOwnAcpCompactDraft(owner.ThreadId, _composerDraftVisit, rawText) || CurrentProject?.IsRemote == true ||
            IsStaticPreview || IsScheduledWorker || IsOrchestrationClosing || IsActiveThreadRunning ||
            IsActiveThreadSettling || IsActiveThreadStopping || IsMultiModel || HasFreshComposerContext ||
            HasPendingPreviewAction || HasRunningAgentChildren(owner.ThreadId) ||
            (_queues.TryGetValue(owner.ThreadId, out var queue) && queue.Count != 0))
        {
            AttachmentFeedback = UiText.T("当前无法压缩原 ACP 会话，草稿已保留。");
            return;
        }

        var visit = _composerDraftVisit;
        // Keep this draft in its usual store throughout native negotiation.
        // Refusal, cancellation, a view switch or another writer must not
        // trigger an automatic reconstruction of an older draft.
        FlushComposerTextDraft();
        ComposerDraftWriteGuard baseline;
        try { baseline = store.ReadComposerDraftWriteGuard(owner.ThreadId); }
        catch (DbException) { return; }
        if (baseline.Body != rawText || baseline.ReplyTurnId is not null ||
            !CanOwnAcpCompactDraft(owner.ThreadId, visit, rawText)) return;
        var intent = new AcpCompactComposerIntent(owner.ThreadId, visit, selection, rawText, baseline);
        await RunProviderTurnsAsync(owner, new ComposerSubmission("/compact", [], selection.InstanceId, [])
        {
            AcpCompactIntent = intent,
            SuppressAutomaticContinuation = true,
            SuppressAutomaticWorkspaceRestore = true
        }, [selection]);
        if (!intent.Settled || !CanOwnAcpCompactDraft(owner.ThreadId, visit, rawText)) return;

        try
        {
            if (!store.TryRetryComposerDraftWrite(owner.ThreadId, intent.DraftBaseline, "")) return;
        }
        catch (DbException) { return; }
        if (!CanOwnAcpCompactDraft(owner.ThreadId, visit, rawText)) return;
        SetComposerDraftFields("", null, persist: false, files: []);
        DismissComposerSuggestions();
        ComposerDispatchAccepted?.Invoke();
    }

    private bool CanOwnAcpCompactDraft(string owner, long visit, string rawText) =>
        ActiveThread?.ThreadId == owner && ComposerContextId == owner && _composerDraftVisit == visit &&
        !_archivedThreads.Contains(owner) && ComposerText == rawText && ReplyDraft is null && Attachments.Count == 0;
}
