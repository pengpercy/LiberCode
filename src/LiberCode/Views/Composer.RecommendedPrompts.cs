using Avalonia.Controls;
using LiberCode.Core.Composer;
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
        void ClearOffer()
        {
            offeredWorkspace = null;
            offeredThreadId = null;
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
        menu.Opened += (_, args) =>
        {
            if (!ReferenceEquals(args.Source, menu)) return;
            ClearOffer();
            if (CanInsertCodeFence() && MessageInput.Text is not { Length: > 0 } &&
                DataContext is MainWindowViewModel workspace && workspace.RecommendedPromptTargetId is { } threadId)
            {
                offeredWorkspace = workspace;
                offeredThreadId = threadId;
            }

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
