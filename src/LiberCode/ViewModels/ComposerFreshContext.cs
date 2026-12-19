using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // A local draft choice, not a command to clear stored conversation history.
    private readonly HashSet<string> _freshComposerContext = new(StringComparer.Ordinal);

    public bool HasFreshComposerContext => ActiveThread is { } thread && _freshComposerContext.Contains(thread.ThreadId);

    private bool CanArmFreshComposerContext =>
        !IsStaticPreview && CanWriteMainConversation && !IsEditingQueuedPrompt && !HasProviderQuestion &&
        !HasPendingPreviewAction && ActiveThread is { } thread && !_archivedThreads.Contains(thread.ThreadId) &&
        thread.Turns.Count > 0 &&
        SelectedProvider?.Configuration?.RemoteHost is not { Length: > 0 } &&
        Projects.FirstOrDefault(project => project.Id == thread.ProjectId)?.Configuration.RemoteHost is not { Length: > 0 } &&
        CurrentSelection() is not null && !IsActiveThreadSettling && !IsMultiModel;

    private bool TryHandleFreshComposerCommand(string prompt)
    {
        if (!prompt.Trim().Equals("/clear", StringComparison.OrdinalIgnoreCase)) return false;
        if (!CanArmFreshComposerContext || ActiveThread is not { } thread || Attachments.Count != 0 || ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("请在已有本机会话中单独输入 /clear，不带附件或引用。");
            return true;
        }
        ArmFreshComposerContext(thread.ThreadId, "");
        return true;
    }

    private void ArmFreshComposerContext(string threadId, string remainingDraft)
    {
        _freshComposerContext.Add(threadId);
        ComposerText = remainingDraft;
        AttachmentFeedback = "";
        DismissComposerSuggestions();
        NotifyFreshComposerContext();
    }

    [RelayCommand]
    private void CancelFreshComposerContext()
    {
        if (ActiveThread is { } thread) ConsumeFreshComposerContext(thread.ThreadId);
    }

    private void ConsumeFreshComposerContext(string threadId)
    {
        if (_freshComposerContext.Remove(threadId)) NotifyFreshComposerContext();
    }

    private void NotifyFreshComposerContext()
    {
        OnPropertyChanged(nameof(HasFreshComposerContext));
        NotifyQueueOnlyFollowUp();
        OnPropertyChanged(nameof(OffersCodexManualResume));
        RefreshPendingHandoffPresentation();
    }
}

public sealed partial class ChatTurnViewModel
{
    public bool ShowFreshSession => Record.Execution is { Started: true, FreshContext: true };
}
