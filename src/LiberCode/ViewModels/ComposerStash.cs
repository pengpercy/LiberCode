using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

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

    [RelayCommand]
    private void RestoreProjectComposerStashChoice(ProjectComposerStashChoice? choice)
    {
        if (choice is not null) RunComposerStash(anotherConversationInLocalProject: true, choice);
    }

    private void RunComposerStash(bool anotherConversationInLocalProject, ProjectComposerStashChoice? choice = null)
    {
        if (ComposerStashBlocked) return;

        if (PersistentEngine is not { } store || ActiveThread is not { } thread)
        {
            AttachmentFeedback = UiText.T("请先打开本机会话，再暂存提示词。");
            return;
        }
        if (choice is not null && choice.DestinationThreadId != thread.ThreadId)
        {
            AttachmentFeedback = UiText.T("会话已切换，请重新打开暂存列表。");
            return;
        }

        if (Attachments.Count > 0 || ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("暂存目前只支持文字；附件和回复没有改动。");
            return;
        }
        var body = ComposerText;
        if (anotherConversationInLocalProject)
        {
            if (CurrentProject is not { IsRemote: false, IsArchived: false } || _archivedThreads.Contains(thread.ThreadId))
            {
                AttachmentFeedback = UiText.T("只能在当前本机项目的未归档会话中取回暂存。");
                return;
            }
            if (body.Length > 0)
            {
                AttachmentFeedback = UiText.T("请先清空当前输入框，再取回其他会话的暂存。");
                return;
            }
        }
        if (body.Length > 0 && string.IsNullOrWhiteSpace(body))
            return;

        try
        {
            FlushComposerTextDraft();
            if (body.Length == 0)
            {
                var restored = choice is not null
                    ? store.TryRestoreProjectComposerStashEntry(thread.ThreadId, choice.Entry.Id, choice.Entry.Token)
                    : anotherConversationInLocalProject ? store.TryRestoreLatestProjectComposerStash(thread.ThreadId)
                    : store.TryRestoreStashedComposerDraft(thread.ThreadId);
                if (restored is null)
                {
                    AttachmentFeedback = UiText.T(choice is not null
                        ? "选中的暂存已不可用，或当前会话已有已保存草稿。"
                        : anotherConversationInLocalProject ? "当前本机项目的其他会话没有可取回的暂存，或此会话已有已保存草稿。"
                        : "没有可取回的暂存，或此会话已有已保存草稿。");
                    return;
                }
                SetComposerDraftFields(restored, null, persist: false);
                AttachmentFeedback = "";
            }
            else
            {
                if (!store.TryStashComposerDraft(thread.ThreadId, body))
                {
                    AttachmentFeedback = UiText.T("未能暂存。请检查草稿或先取回旧暂存；当前文字没有改动。");
                    return;
                }
                SetComposerDraftFields("", null, persist: false);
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
