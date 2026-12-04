using System.Data.Common;
using CommunityToolkit.Mvvm.Input;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [RelayCommand]
    private void ToggleComposerStash()
    {
        if (_creatingThread || _savingComposerQueue || _composerImports > 0 || HasPendingPreviewAction ||
            IsBrowsingComposerHistory || IsOverlayOpen || IsModelPickerOpen || IsImportedPreview)
            return;

        if (PersistentEngine is not { } store || ActiveThread is not { } thread)
        {
            AttachmentFeedback = UiText.T("请先打开本机会话，再暂存提示词。");
            return;
        }
        if (Attachments.Count > 0 || ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("暂存目前只支持文字；附件和回复没有改动。");
            return;
        }
        var body = ComposerText;
        if (body.Length > 0 && string.IsNullOrWhiteSpace(body))
            return;

        try
        {
            FlushComposerTextDraft();
            if (body.Length == 0)
            {
                if (store.TryRestoreStashedComposerDraft(thread.ThreadId) is not { } restored)
                {
                    AttachmentFeedback = UiText.T("没有可取回的暂存，或此会话已有已保存草稿。");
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
