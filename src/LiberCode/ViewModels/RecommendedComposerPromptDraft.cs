using System.Data.Common;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal string? RecommendedPromptTargetId =>
        PromptShareTargetId is { } id && ComposerText.Length == 0 &&
        ReplyDraft is null && Attachments.Count == 0 &&
        !IsActiveThreadRunning &&
        (_pendingComposerTextDraft is not { IsProject: false } pending || pending.Id != id) &&
        !_composerTextDraftRetries.ContainsKey(id) ? id : null;

    internal bool ApplyRecommendedComposerPrompt(string offeredThreadId, string localizedBody)
    {
        if (RecommendedPromptTargetId is not { } activeId || activeId != offeredThreadId ||
            PersistentEngine is not { } store)
            return false;

        try
        {
            if (store.TryInsertRecommendedComposerDraft(offeredThreadId, activeId,
                    ComposerText, ReplyDraft is not null, Attachments.Count > 0, localizedBody))
            {
                SetComposerDraftFields(localizedBody, null, persist: false);
                DismissComposerSuggestions();
                return true;
            }

            AttachmentFeedback = UiText.T("当前草稿有内容，未覆盖。");
        }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T("未能保存到空白草稿；现有草稿未改动。");
        }
        return false;
    }
}
