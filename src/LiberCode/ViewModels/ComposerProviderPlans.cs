using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [RelayCommand]
    private void PrepareProviderPlanImplementation(TurnActivityViewModel? source)
    {
        if (!CanWriteMainConversation || source?.Item.Plan is not { HasProposal: true } plan || ActiveThread is not { } owner)
            return;
        if (IsActiveThreadRunning || HasProviderQuestion || HasPendingPreviewAction ||
            !string.IsNullOrWhiteSpace(ComposerText) || Attachments.Count > 0 || ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("请先完成本轮或保存现有草稿，再加入计划。");
            return;
        }

        // Check the authoritative thread, not just the visible paginated segment.
        // A stale click, hidden card or prior thread cannot prepare instructions.
        var latest = owner.Turns.Reverse()
            .SelectMany(turn => turn.Activities.Reverse())
            .FirstOrDefault(activity => activity.Kind == ActivityKind.Plan && activity.Plan?.HasProposal == true);
        if (latest is null || latest != source.Item ||
            !ActiveTurns.Any(turn => !turn.IsLive && turn.VisibleActivities.Any(activity => ReferenceEquals(activity, source))))
        {
            AttachmentFeedback = UiText.T("此计划已不是当前会话中最新的计划。");
            return;
        }
        ComposerText = UiText.T("请按以下计划实施：") + "\n\n" + plan.ProposedMarkdown;
    }
}
