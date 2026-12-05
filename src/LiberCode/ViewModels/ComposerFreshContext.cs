using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // A local draft choice, not a command to clear stored conversation history.
    private readonly HashSet<string> _freshComposerContext = new(StringComparer.Ordinal);

    public bool HasFreshComposerContext => ActiveThread is { } thread && _freshComposerContext.Contains(thread.ThreadId);

    private bool CanArmFreshComposerContext =>
        !IsStaticPreview && ActiveThread is { } thread && !_archivedThreads.Contains(thread.ThreadId) &&
        thread.Turns.Any(turn => turn.Execution is { Started: true } || !string.IsNullOrWhiteSpace(turn.AssistantMarkdown)) &&
        SelectedProvider?.Configuration?.RemoteHost is not { Length: > 0 } &&
        Projects.FirstOrDefault(project => project.Id == thread.ProjectId)?.Configuration.RemoteHost is not { Length: > 0 } &&
        CurrentSelection() is not null && !IsRunning(thread) && !IsActiveThreadSettling && !IsMultiModel;

    private bool TryHandleFreshComposerCommand(string prompt)
    {
        if (prompt.Trim() != "/clear") return false;
        if (!CanArmFreshComposerContext || ActiveThread is not { } thread || Attachments.Count != 0 || ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("请在空闲的已有本机会话中单独输入 /clear，不带附件或引用。");
            return true;
        }
        _freshComposerContext.Add(thread.ThreadId);
        ComposerText = "";
        AttachmentFeedback = "";
        DismissComposerSuggestions();
        NotifyFreshComposerContext();
        return true;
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
        RefreshPendingHandoffPresentation();
    }
}

public sealed partial class ChatTurnViewModel
{
    public bool ShowFreshSession => Record.Execution is { Started: true, FreshContext: true };
}
