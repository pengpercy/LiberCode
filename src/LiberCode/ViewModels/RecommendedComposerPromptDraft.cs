using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal string? RecommendedPromptTargetId =>
        PromptShareTargetId is { } id && ComposerText.Length == 0 &&
        ReplyDraft is null && Attachments.Count == 0 &&
        !IsActiveThreadRunning &&
        (_pendingComposerTextDraft is not { IsProject: false } pending || pending.Id != id) &&
        !_composerTextDraftRetries.ContainsKey(id) ? id : null;

    internal ThreadGoalSnapshot? ReadRecommendedComposerGoal(string offeredThreadId)
    {
        if (offeredThreadId != RecommendedPromptTargetId) return null;
        try { return ReadThreadGoal(offeredThreadId); }
        catch (DbException) { return null; }
    }

    internal bool ApplyRecommendedComposerPrompt(string offeredThreadId, string localizedBody, string? expectedGoalRevision = null)
    {
        if (RecommendedPromptTargetId is not { } activeId || activeId != offeredThreadId ||
            PersistentEngine is not { } store)
            return false;

        try
        {
            var inserted = expectedGoalRevision is null
                ? store.TryInsertRecommendedComposerDraft(offeredThreadId, activeId,
                    ComposerText, ReplyDraft is not null, Attachments.Count > 0, localizedBody)
                : store.TryInsertGoalRecommendationDraft(offeredThreadId, expectedGoalRevision, localizedBody);
            if (inserted)
            {
                SetComposerDraftFields(localizedBody, null, persist: false);
                DismissComposerSuggestions();
                return true;
            }

            AttachmentFeedback = UiText.T(expectedGoalRevision is null ? "当前草稿有内容，未覆盖。"
                : "目标或草稿已更改，未插入提示词。");
        }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T("未能保存到空白草稿；现有草稿未改动。");
        }
        return false;
    }
}
