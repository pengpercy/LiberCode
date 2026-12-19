using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private sealed record InlinePromptOffer(MainWindowViewModel Workspace, string ThreadId, long Visit, string Body);
    private InlinePromptOffer? _inlinePromptOffer;
    private string? _inlinePromptPlaceholder;

    private bool CanPresentInlinePrompt(InlinePromptOffer offer) =>
        ReferenceEquals(DataContext, offer.Workspace) && offer.Visit == offer.Workspace.ComposerDraftVisit &&
        offer.ThreadId == offer.Workspace.RecommendedPromptTargetId && TopLevel.GetTopLevel(this) is { } &&
        MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled &&
        MessageInput.Text is not { Length: > 0 } && MessageInput.SelectionStart == MessageInput.SelectionEnd &&
        !offer.Workspace.IsComposerMenuOpen && !offer.Workspace.HasFreshComposerContext &&
        !offer.Workspace.HasProviderQuestion && !offer.Workspace.IsCitationCommentOpen &&
        !offer.Workspace.IsModelPickerOpen && !offer.Workspace.IsSettingsOpen &&
        !offer.Workspace.IsOverlayOpen && !offer.Workspace.IsThreadFindOpen && !offer.Workspace.IsComposerMediaActive && CanInsertCodeFence();

    private void PresentInlinePrompt(InlinePromptOffer offer)
    {
        if (!CanPresentInlinePrompt(offer) || !MessageInput.Focus()) return;
        DismissInlinePrompt();
        _inlinePromptOffer = offer;
        offer.Workspace.PropertyChanged += OnInlinePromptOwnerChanged;
        _inlinePromptPlaceholder = MessageInput.PlaceholderText;
        MessageInput.SetCurrentValue(TextBox.PlaceholderTextProperty, "");
        InlineRecommendedPrompt.Text = offer.Body;
        InlineRecommendedPrompt.IsVisible = true;
    }

    private void OnInlinePromptOwnerChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_inlinePromptOffer is { } offer && !CanPresentInlinePrompt(offer)) DismissInlinePrompt();
    }

    private void DismissInlinePrompt()
    {
        if (_inlinePromptOffer is not { } offer) return;
        _inlinePromptOffer = null;
        offer.Workspace.PropertyChanged -= OnInlinePromptOwnerChanged;
        InlineRecommendedPrompt.IsVisible = false;
        InlineRecommendedPrompt.Text = null;
        MessageInput.SetCurrentValue(TextBox.PlaceholderTextProperty, _inlinePromptPlaceholder);
        _inlinePromptPlaceholder = null;
    }

    private bool TryHandleInlinePromptKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || !ReferenceEquals(sender, MessageInput) || !MessageInput.IsFocused ||
            args.KeyModifiers != KeyModifiers.None || _inlinePromptOffer is not { } offer ||
            !InlineRecommendedPrompt.IsEffectivelyVisible || args.Key is not (Key.Escape or Key.Tab or Key.Right))
            return false;
        var owned = CanPresentInlinePrompt(offer);
        DismissInlinePrompt();
        if (!owned || args.Key != Key.Escape && !offer.Workspace.ApplyRecommendedComposerPrompt(offer.ThreadId, offer.Body))
            return false;
        if (args.Key != Key.Escape) FocusEditorAtEndCore();
        args.Handled = true;
        return true;
    }

    private void AddRecommendedPrompts(ContextMenu menu)
    {
        var suggested = new MenuItem { Name = "RecommendedComposerPrompts", IsEnabled = false };
        menu.Items.Add(suggested);
        var children = new List<(RecommendedComposerPrompt Prompt, MenuItem Item)>();
        var showInline = new MenuItem { Name = "ArmInlineRecommendedPrompt" };
        InlinePromptOffer? pendingInline = null;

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
        showInline.Click += (_, _) =>
        {
            if (offeredWorkspace is { } workspace && offeredThreadId is { } threadId)
            {
                var offer = new InlinePromptOffer(workspace, threadId, workspace.ComposerDraftVisit, UiText.T("运行检查"));
                if (CanPresentInlinePrompt(offer)) pendingInline = offer;
            }
        };
        suggested.Items.Add(showInline);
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
            pendingInline = null;
            DismissInlinePrompt();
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
            showInline.Header = UiText.T("显示行内建议");
            showInline.IsEnabled = offeredThreadId is not null;
            foreach (var (prompt, item) in children)
                item.Header = UiText.T(prompt.LabelKey);
        };
        menu.Closed += (_, args) =>
        {
            if (!ReferenceEquals(args.Source, menu)) return;
            ClearOffer();
            if (pendingInline is not { } offer) return;
            pendingInline = null;
            Dispatcher.UIThread.Post(() => PresentInlinePrompt(offer), DispatcherPriority.Loaded);
        };
    }
}
