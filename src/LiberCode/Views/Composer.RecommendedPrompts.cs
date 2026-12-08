using Avalonia.Controls;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private void AddRecommendedPrompts(ContextMenu menu)
    {
        var suggested = new MenuItem { Name = "RecommendedComposerPrompts", IsEnabled = false };
        menu.Items.Add(suggested);
        var children = new List<(RecommendedComposerPrompt Prompt, MenuItem Item)>();

        MainWindowViewModel? offeredWorkspace = null;
        string? offeredThreadId = null;
        ThreadGoalSnapshot? offeredGoal = null;
        void ClearOffer()
        {
            offeredWorkspace = null;
            offeredThreadId = null;
            offeredGoal = null;
        }

        foreach (var prompt in RecommendedComposerPrompts.All)
        {
            var item = new MenuItem { Name = "RecommendedPrompt_" + prompt.Id };
            item.Click += (_, _) =>
            {
                var workspace = offeredWorkspace;
                var threadId = offeredThreadId;
                ClearOffer();
                if (workspace is null || threadId is null || !ReferenceEquals(workspace, DataContext) ||
                    !CanInsertCodeFence() || MessageInput.Text is { Length: > 0 })
                    return;

                if (!workspace.ApplyRecommendedComposerPrompt(threadId, UiText.T(prompt.BodyKey))) return;
                MessageInput.Focus();
                MessageInput.CaretIndex = MessageInput.Text?.Length ?? 0;
            };
            suggested.Items.Add(item);
            children.Add((prompt, item));
        }
        var goalItem = new MenuItem { Name = "RecommendedPrompt_savedGoal" };
        goalItem.Click += (_, _) =>
        {
            var workspace = offeredWorkspace;
            var threadId = offeredThreadId;
            var goal = offeredGoal;
            ClearOffer();
            if (workspace is null || threadId is null || goal is not { Objective: { Length: > 0 } objective, Revision: { } revision } ||
                !ReferenceEquals(workspace, DataContext) || !CanInsertCodeFence() || MessageInput.Text is { Length: > 0 })
                return;
            var body = UiText.T("请对照下面的会话目标，说明当前进展、尚未完成的事项和建议的下一步。先不要执行。") +
                "\n\n" + objective;
            if (!workspace.ApplyRecommendedComposerPrompt(threadId, body, revision)) return;
            MessageInput.Focus();
            MessageInput.CaretIndex = MessageInput.Text?.Length ?? 0;
        };
        suggested.Items.Add(goalItem);

        menu.Opened += (_, args) =>
        {
            if (!ReferenceEquals(args.Source, menu)) return;
            ClearOffer();
            if (CanInsertCodeFence() && MessageInput.Text is not { Length: > 0 } &&
                DataContext is MainWindowViewModel workspace && workspace.RecommendedPromptTargetId is { } threadId)
            {
                offeredWorkspace = workspace;
                offeredThreadId = threadId;
                offeredGoal = workspace.ReadRecommendedComposerGoal(threadId);
            }

            goalItem.Header = UiText.T("对照会话目标");
            goalItem.IsVisible = offeredGoal is { Objective: { Length: > 0 }, Revision: not null };
            suggested.Header = UiText.T("推荐提示词");
            suggested.IsEnabled = offeredThreadId is not null;
            foreach (var (prompt, item) in children)
                item.Header = UiText.T(prompt.LabelKey);
        };
        menu.Closed += (_, args) =>
        {
            if (ReferenceEquals(args.Source, menu)) ClearOffer();
        };
    }
}
