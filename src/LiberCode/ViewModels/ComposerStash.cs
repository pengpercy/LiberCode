using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed record ThreadComposerStashChoice(string DestinationThreadId, ThreadComposerStashEntry Entry);
public sealed record ProjectComposerStashChoice(string DestinationThreadId, ProjectComposerStashEntry Entry);

public sealed partial class MainWindowViewModel
{
    [RelayCommand]
    private void ToggleComposerStash() => RunComposerStash();

    [RelayCommand]
    private Task RestoreProjectComposerStashAsync() => RestoreVerifiedProjectStashAsync();

    private bool _restoringProjectComposerStash;

    private bool ComposerStashBlocked => _creatingThread || IsSavingCurrentComposerQueue || _composerImports > 0 || HasPendingPreviewAction ||
        IsBrowsingComposerHistory || IsOverlayOpen || IsModelPickerOpen || IsImportedPreview;

    internal IReadOnlyList<ProjectComposerStashChoice> GetProjectComposerStashChoices()
    {
        if (ComposerStashBlocked || PersistentEngine is not { } store || ActiveThread is not { } thread ||
            CurrentProject is not { IsRemote: false, IsArchived: false } || _archivedThreads.Contains(thread.ThreadId))
            return [];
        return store.ListProjectComposerStash(thread.ThreadId, includeAttachments: true)
            .Select(entry => new ProjectComposerStashChoice(thread.ThreadId, entry)).ToArray();
    }

    internal IReadOnlyList<ThreadComposerStashChoice> GetThreadComposerStashChoices()
    {
        if (ComposerStashBlocked || PersistentEngine is not { } store || ActiveThread is not { } thread)
            return [];
        return store.ListThreadComposerStash(thread.ThreadId)
            .Select(entry => new ThreadComposerStashChoice(thread.ThreadId, entry)).ToArray();
    }

    public bool HasNativeThreadStash => ReadNativeStashChoices().Count > 0;
    internal long NativeStashVisit => _composerDraftVisit;

    internal bool OwnsNativeStashPopup(string threadId, long visit) =>
        !IsStaticPreview && CanWriteMainConversation && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } && !_archivedThreads.Contains(threadId) &&
        ActiveThread?.ThreadId == threadId && visit == _composerDraftVisit && !ComposerStashBlocked;

    internal IReadOnlyList<ThreadComposerStashChoice> ReadNativeStashChoices()
    {
        if (ActiveThread?.ThreadId is not { } thread || !OwnsNativeStashPopup(thread, _composerDraftVisit)) return [];
        try { return GetThreadComposerStashChoices(); }
        catch (DbException) { return []; }
    }

    internal bool TryRestoreNativeStashChoice(ThreadComposerStashChoice choice, long visit) =>
        OwnsNativeStashPopup(choice.DestinationThreadId, visit) &&
        RunComposerStash(choice.DestinationThreadId, choice.Entry.Id, choice.Entry.Token);

    internal bool TryDeleteNativeStashChoice(ThreadComposerStashChoice choice, long visit)
    {
        if (!OwnsNativeStashPopup(choice.DestinationThreadId, visit) || PersistentEngine is not { } store) return false;
        try
        {
            if (!store.TryDeleteThreadComposerStashEntry(choice.DestinationThreadId, choice.Entry.Id, choice.Entry.Token))
                return false;
            OnPropertyChanged(nameof(HasNativeThreadStash));
            return true;
        }
        catch (DbException) { return false; }
    }

    [RelayCommand]
    private void RestoreThreadComposerStashChoice(ThreadComposerStashChoice? choice)
    {
        if (choice is not null)
            RunComposerStash(choice.DestinationThreadId, choice.Entry.Id, choice.Entry.Token);
    }

    [RelayCommand]
    private Task RestoreProjectComposerStashChoice(ProjectComposerStashChoice? choice) => choice is null
        ? Task.CompletedTask : RestoreVerifiedProjectStashAsync(choice.DestinationThreadId, choice.Entry.Id, choice.Entry.Token);

    private async Task RestoreVerifiedProjectStashAsync(string? destinationId = null, long? entryId = null, string? entryToken = null)
    {
        if (ComposerStashBlocked || _restoringProjectComposerStash) return;
        if (PersistentEngine is not { } store || ActiveThread is not { } thread ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project || _archivedThreads.Contains(thread.ThreadId))
        {
            AttachmentFeedback = UiText.T("只能在当前本机项目的未归档会话中取回暂存。");
            return;
        }
        if (destinationId is not null && destinationId != thread.ThreadId)
        {
            AttachmentFeedback = UiText.T("会话已切换，请重新打开暂存列表。");
            return;
        }
        bool DraftEmpty() => ComposerText.Length == 0 && Attachments.Count == 0 && ReplyDraft is null;
        if (!DraftEmpty())
        {
            AttachmentFeedback = UiText.T("请先清空当前输入框，再取回其他会话的暂存。");
            return;
        }

        var visit = _composerDraftVisit;
        var config = project.Configuration;
        var location = project.Location;
        bool StillTarget() => visit == _composerDraftVisit && ActiveThread?.ThreadId == thread.ThreadId &&
            ReferenceEquals(CurrentProject, project) && project.Location == location && project.Configuration == config &&
            !_archivedThreads.Contains(thread.ThreadId);
        _restoringProjectComposerStash = true;
        try
        {
            var transfer = await store.VerifyProjectComposerStashAsync(thread.ThreadId, entryId, entryToken, _hostLifetime.Token);
            if (!StillTarget() || _hostLifetime.IsCancellationRequested) return;
            if (!DraftEmpty() || ComposerStashBlocked || transfer is null ||
                store.TryCommitProjectComposerStash(transfer) is not { } restored)
            {
                AttachmentFeedback = UiText.IsEnglish
                    ? "Could not restore the stash. The draft, saved stash, and any attachments were left unchanged."
                    : "未能取回暂存。当前草稿、源暂存及附件没有改动。";
                return;
            }
            RestoreCommittedStash(store, thread, restored);
            if (transfer.DropsSourceReply)
                AttachmentFeedback = UiText.IsEnglish
                    ? "Restored the stash without its original conversation reply reference."
                    : "暂存已取回，未带入原会话的回复引用。";
            DismissComposerSuggestions();
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        catch (DbException)
        {
            if (StillTarget()) AttachmentFeedback = UiText.T("暂存暂不可用；当前草稿没有改动。");
        }
        finally { _restoringProjectComposerStash = false; }
    }

    private void RestoreCommittedStash(SqliteOrchestrationEngine store, LiberCode.Contracts.ThreadRecord thread, StashedComposerDraft restored)
    {
        _composerTextDraftRetries.Remove(thread.ThreadId);
        ClearPendingStashEdit(thread.ThreadId);
        var restoredReply = RestoreComposerReplyReference(thread, restored.ReplyTurnId);
        var restoredFiles = restored.Attachments.Select(item => ComposerAttachment.FromQueue(store.QueuedFiles, item)).ToArray();
        AttachmentFeedback = "";
        SetComposerDraftFields(restored.Body, restoredReply, persist: false, files: restoredFiles);
        ShowMissingComposerAttachments();
    }

    private bool RunComposerStash(string? destinationThreadId = null, long? stashId = null, string? stashToken = null)
    {
        if (ComposerStashBlocked || _restoringProjectComposerStash) return false;

        if (PersistentEngine is not { } store || ActiveThread is not { } thread)
        {
            AttachmentFeedback = UiText.T("请先打开本机会话，再暂存提示词。");
            return false;
        }
        if (destinationThreadId is not null && destinationThreadId != thread.ThreadId)
        {
            AttachmentFeedback = UiText.T("会话已切换，请重新打开暂存列表。");
            return false;
        }

        var hasRichDraft = Attachments.Count > 0 || ReplyDraft is not null;
        var body = ComposerText;
        var hasDraft = body.Length > 0 || hasRichDraft;
        if (stashId.HasValue && hasDraft)
        {
            AttachmentFeedback = UiText.T("请先清空当前输入框，再取回选中的暂存。");
            return false;
        }
        if (hasDraft && !hasRichDraft && string.IsNullOrWhiteSpace(body))
            return false;

        var files = CachedDraftAttachments();
        var replyTurnId = ToolStepCitation.StorageKey(ReplyDraft);
        if (files.Length != Attachments.Count || (ReplyDraft is { } reply && reply.ThreadId != thread.ThreadId))
        {
            AttachmentFeedback = UiText.T("附件或回复还不能暂存；当前草稿没有改动。");
            return false;
        }

        try
        {
            if (!hasDraft)
            {
                var restored = stashId is { } id && stashToken is { } token
                    ? store.TryRestoreFullThreadComposerStashEntry(thread.ThreadId, id, token)
                    : store.TryRestoreFullStashedComposerDraft(thread.ThreadId);
                if (restored is null)
                {
                    AttachmentFeedback = UiText.T(stashId.HasValue
                        ? "选中的暂存已不可用，或当前会话已有已保存草稿。"
                        : "没有可取回的暂存，或此会话已有已保存草稿。");
                    return false;
                }
                RestoreCommittedStash(store, thread, restored);
            }
            else
            {
                if (!TryGetPendingStashGuard(thread.ThreadId, out var pendingGuard) ||
                    !store.TryStashComposerDraft(thread.ThreadId, body, replyTurnId, files, pendingGuard))
                {
                    AttachmentFeedback = UiText.T("未能暂存。请检查草稿或先取回旧暂存；当前草稿没有改动。");
                    return false;
                }
                _composerTextDraftRetries.Remove(thread.ThreadId);
                ClearPendingStashEdit(thread.ThreadId);
                CancelComposerDraftOperations(thread.ThreadId);
                InvalidateComposerVoice();
                SetComposerDraftFields("", null, persist: false, files: []);
                AttachmentFeedback = UiText.T("提示词已暂存。输入框为空时再次使用暂存命令即可取回。");
            }
            DismissComposerSuggestions();
            OnPropertyChanged(nameof(HasNativeThreadStash));
            return true;
        }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T("暂存暂不可用；当前草稿没有改动。");
            return false;
        }
    }
}
