using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUserMessageContent))]
    private bool _isScheduledPromptExpanded;

    public ScheduledPromptOrigin? ScheduledPrompt => !Record.IsInherited ? Record.Execution?.ScheduledPrompt : null;
    public bool HasScheduledPrompt => ScheduledPrompt is not null;
    public string ScheduledPromptLabel => ScheduledPrompt is { } source
        ? TimelineWorkText.Format("定时任务 · {0}", source.Title) : "";
    public bool ShowUserMessageContent => (!HasScheduledPrompt || IsScheduledPromptExpanded) &&
        (!HasThreadSender || IsUserMessageDisclosureOpen);
    public bool ShowUserTextBody => HasUserMessageDisplayText && ShowUserMessageContent;

    partial void OnIsScheduledPromptExpandedChanged(bool value)
    {
        if (value) IsUserMessageDisclosureOpen = true;
        OnPropertyChanged(nameof(ShowUserTextBody));
    }

    private void RefreshScheduledPrompt()
    {
        OnPropertyChanged(nameof(ScheduledPrompt));
        OnPropertyChanged(nameof(HasScheduledPrompt));
        OnPropertyChanged(nameof(ScheduledPromptLabel));
        OnPropertyChanged(nameof(ShowUserMessageContent));
        OnPropertyChanged(nameof(ShowUserTextBody));
    }
}

public sealed partial class MainWindowViewModel
{
    internal async Task OpenScheduledPromptTaskAsync(ChatTurnViewModel turn)
    {
        if (turn.ScheduledPrompt is not { } source || ActiveThread is not { } thread ||
            thread.ProjectId != source.ProjectId || Settings.ScheduledTasks is not { } tasks) return;
        var visit = _composerDraftVisit;
        bool OwnsSource() => !IsOrchestrationClosing && !IsStaticPreview && ActiveThread?.ThreadId == thread.ThreadId &&
            _composerDraftVisit == visit && !_archivedThreads.Contains(thread.ThreadId) &&
            CurrentProject?.IsRemote != true && ActiveTurns.Contains(turn) && turn.ScheduledPrompt == source;
        if (!OwnsSource()) return;

        // The immutable timeline origin identifies the exact definition; the
        // current store still authorizes it before opening the native editor.
        await tasks.TryEditExactAsync(source.TaskId, definition =>
            OwnsSource() && definition.ProjectId == source.ProjectId && string.IsNullOrEmpty(definition.EnvironmentHost),
            revealOwningLocalScope: stillOwns =>
            {
                if (!stillOwns()) return;
                Settings.OpenPage("Scheduled Tasks");
                if (stillOwns()) IsSettingsOpen = true;
            });
    }
}
