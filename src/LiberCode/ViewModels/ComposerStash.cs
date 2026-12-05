using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed record ThreadComposerStashChoice(string DestinationThreadId, ThreadComposerStashEntry Entry);
public sealed record ProjectComposerStashChoice(string DestinationThreadId, ProjectComposerStashEntry Entry);

public sealed partial class MainWindowViewModel
{
    [RelayCommand]
    private void ToggleComposerStash() => RunComposerStash(anotherConversationInLocalProject: false);

    [RelayCommand]
    private void RestoreProjectComposerStash() => RunComposerStash(anotherConversationInLocalProject: true);

    private bool ComposerStashBlocked => _creatingThread || _savingComposerQueue || _composerImports > 0 || HasPendingPreviewAction ||
        IsBrowsingComposerHistory || IsOverlayOpen || IsModelPickerOpen || IsImportedPreview;

    internal IReadOnlyList<ProjectComposerStashChoice> GetProjectComposerStashChoices()
    {
        if (ComposerStashBlocked || PersistentEngine is not { } store || ActiveThread is not { } thread ||
            CurrentProject is not { IsRemote: false, IsArchived: false } || _archivedThreads.Contains(thread.ThreadId))
            return [];
        return store.ListProjectComposerStash(thread.ThreadId)
            .Select(entry => new ProjectComposerStashChoice(thread.ThreadId, entry)).ToArray();
    }

    internal IReadOnlyList<ThreadComposerStashChoice> GetThreadComposerStashChoices()
    {
        if (ComposerStashBlocked || PersistentEngine is not { } store || ActiveThread is not { } thread)
            return [];
        return store.ListThreadComposerStash(thread.ThreadId)
            .Select(entry => new ThreadComposerStashChoice(thread.ThreadId, entry)).ToArray();
    }

    [RelayCommand]
    private void RestoreThreadComposerStashChoice(ThreadComposerStashChoice? choice)
    {
        if (choice is not null)
            RunComposerStash(anotherConversationInLocalProject: false, choice.DestinationThreadId, choice.Entry.Id, choice.Entry.Token);
    }

    [RelayCommand]
    private void RestoreProjectComposerStashChoice(ProjectComposerStashChoice? choice)
    {
        if (choice is not null)
            RunComposerStash(anotherConversationInLocalProject: true, choice.DestinationThreadId, choice.Entry.Id, choice.Entry.Token);
    }

    private void RunComposerStash(bool anotherConversationInLocalProject, string? destinationThreadId = null,
        long? stashId = null, string? stashToken = null)
    {
        if (ComposerStashBlocked) return;

        if (PersistentEngine is not { } store || ActiveThread is not { } thread)
        {
            AttachmentFeedback = UiText.T("请先打开本机会话，再暂存提示词。");
            return;
        }
        if (destinationThreadId is not null && destinationThreadId != thread.ThreadId)
        {
            AttachmentFeedback = UiText.T("会话已切换，请重新打开暂存列表。");
            return;
        }

        var hasRichDraft = Attachments.Count > 0 || ReplyDraft is not null;
        var body = ComposerText;
        var hasDraft = body.Length > 0 || hasRichDraft;
        if (anotherConversationInLocalProject)
        {
            if (CurrentProject is not { IsRemote: false, IsArchived: false } || _archivedThreads.Contains(thread.ThreadId))
            {
                AttachmentFeedback = UiText.T("只能在当前本机项目的未归档会话中取回暂存。");
                return;
            }
            if (hasDraft)
            {
                AttachmentFeedback = UiText.T("请先清空当前输入框，再取回其他会话的暂存。");
                return;
            }
        }
        if (stashId.HasValue && hasDraft)
        {
            AttachmentFeedback = UiText.T("请先清空当前输入框，再取回选中的暂存。");
            return;
        }
        if (hasDraft && !hasRichDraft && string.IsNullOrWhiteSpace(body))
            return;

        var files = CachedDraftAttachments();
        var replyTurnId = ReplyDraft?.TurnId;
        if (files.Length != Attachments.Count || (ReplyDraft is { } reply && reply.ThreadId != thread.ThreadId))
        {
            AttachmentFeedback = UiText.T("附件或回复还不能暂存；当前草稿没有改动。");
            return;
        }

        try
        {
            if (!hasDraft)
            {
                StashedComposerDraft? restored;
                if (anotherConversationInLocalProject)
                {
                    var projectBody = stashId is { } projectId && stashToken is { } projectToken
                        ? store.TryRestoreProjectComposerStashEntry(thread.ThreadId, projectId, projectToken)
                        : store.TryRestoreLatestProjectComposerStash(thread.ThreadId);
                    restored = projectBody is null ? null : new(projectBody, null, []);
                }
                else
                {
                    restored = stashId is { } id && stashToken is { } token
                        ? store.TryRestoreFullThreadComposerStashEntry(thread.ThreadId, id, token)
                        : store.TryRestoreFullStashedComposerDraft(thread.ThreadId);
                }
                if (restored is null)
                {
                    AttachmentFeedback = UiText.T(stashId.HasValue
                        ? "选中的暂存已不可用，或当前会话已有已保存草稿。"
                        : anotherConversationInLocalProject ? "当前本机项目的其他会话没有可取回的暂存，或此会话已有已保存草稿。"
                        : "没有可取回的暂存，或此会话已有已保存草稿。");
                    return;
                }
                _composerTextDraftRetries.Remove(thread.ThreadId);
                ClearPendingStashEdit(thread.ThreadId);
                var restoredReply = restored.ReplyTurnId is { } turnId &&
                    thread.Turns.FirstOrDefault(turn => turn.TurnId == turnId) is { } savedTurn
                    ? CreateComposerReplyReference(thread.ThreadId, new ChatTurnViewModel(savedTurn)) : null;
                var restoredFiles = restored.Attachments.Select(item => ComposerAttachment.FromQueue(store.QueuedFiles, item)).ToArray();
                AttachmentFeedback = "";
                SetComposerDraftFields(restored.Body, restoredReply, persist: false, files: restoredFiles);
                ShowMissingComposerAttachments();
            }
            else
            {
                if (!TryGetPendingStashGuard(thread.ThreadId, out var pendingGuard) ||
                    !store.TryStashComposerDraft(thread.ThreadId, body, replyTurnId, files, pendingGuard))
                {
                    AttachmentFeedback = UiText.T("未能暂存。请检查草稿或先取回旧暂存；当前草稿没有改动。");
                    return;
                }
                _composerTextDraftRetries.Remove(thread.ThreadId);
                ClearPendingStashEdit(thread.ThreadId);
                SetComposerDraftFields("", null, persist: false, files: []);
                AttachmentFeedback = UiText.T("提示词已暂存。输入框为空时再次使用暂存命令即可取回。");
            }
            DismissComposerSuggestions();
        }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T("暂存暂不可用；当前草稿没有改动。");
        }
    }
}
