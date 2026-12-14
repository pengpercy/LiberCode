using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal static bool CanOfferCodexArtifactTemplate(ChatTurnViewModel turn) =>
        !turn.IsLive && !turn.IsReadOnlyConversation && !turn.Record.IsInherited &&
        turn.Record.Execution is { Selection.Driver: ProviderDriverKind.Codex, Status: ThreadStatus.Completed };

    internal bool OwnsCodexArtifactTemplate(ChatTurnViewModel turn, long visit) =>
        visit == _composerDraftVisit && !IsStaticPreview && CanWriteMainConversation && !IsOrchestrationClosing &&
        PersistentEngine is not null && _viewedAgentId is null && ActiveThread is { LocalSideChatParentId: null } owner &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && owner.ProjectId == project.Id &&
        CanOfferCodexArtifactTemplate(turn) && ActiveTurns.Contains(turn) &&
        Threads.FirstOrDefault(thread => thread.ThreadId == owner.ThreadId) is { LocalSideChatParentId: null } current &&
        current.ProjectId == owner.ProjectId && IsAvailableLocalThread(current) &&
        current.Turns.Any(record => record.TurnId == turn.Record.TurnId &&
            record.Execution is { Selection.Driver: ProviderDriverKind.Codex, Status: ThreadStatus.Completed } &&
            !record.IsInherited && (record.WorkLog?.FinalMarkdown ?? record.AssistantMarkdown) ==
                (turn.Record.WorkLog?.FinalMarkdown ?? turn.Record.AssistantMarkdown));

    internal bool TryAppendCodexArtifactTemplate(ChatTurnViewModel turn, long visit, TranscriptMarkdown.CodexArtifactCard template)
    {
        if (!CanEdit() || ActiveThread is not { } thread || PersistentEngine is not { } store) return false;
        var original = ComposerText;
        var reply = ReplyDraft;
        var body = CodexArtifactTemplateDraft.Append(original, template);
        if (body is null || !ComposerSubmissionValidator.ValidateProviderTurn(body, reply).CanDispatch)
        {
            AttachmentFeedback = UiText.T("草稿太长，未加入模板。");
            return false;
        }
        if (body == original) return true;

        try
        {
            if (_pendingComposerTextDraft is { } pending && (pending.IsProject || pending.Id != thread.ThreadId))
                return false;
            FlushComposerTextDraft();
            if (!CanEdit() || ComposerText != original || ReplyDraft != reply) return false;
            var files = CachedDraftAttachments();
            if (_composerTextDraftRetries.ContainsKey(thread.ThreadId) || files.Length != Attachments.Count ||
                reply is not null && reply.ThreadId != thread.ThreadId ||
                !store.TryReplaceComposerDraftBody(thread.ThreadId, original, OwnedReplyTurn(thread.ThreadId), files, body))
            {
                AttachmentFeedback = UiText.T("草稿已变更或暂不可用；未加入模板。");
                return false;
            }

            _pendingSidebarPark = null;
            SetComposerDraftFields(body, reply, persist: false);
            DismissComposerSuggestions();
            return true;
        }
        catch (DbException)
        {
            if (CanEdit()) AttachmentFeedback = UiText.T("草稿已变更或暂不可用；未加入模板。");
            return false;
        }

        bool CanEdit() => OwnsCodexArtifactTemplate(turn, visit) && !IsBrowsingComposerHistory &&
            !IsEditingQueuedPrompt && !IsSavingCurrentComposerQueue && !ComposerImportInProgress() &&
            !IsComposerMediaActive && !HasProviderQuestion && PendingAction is null && !HasPendingPreviewAction &&
            !IsModelPickerOpen && !IsOverlayOpen && !IsSettingsOpen;
    }
}
