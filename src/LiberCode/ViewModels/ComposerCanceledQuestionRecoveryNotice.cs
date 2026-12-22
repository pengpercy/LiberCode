namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Unmerged answers never touch a peer's draft or a different window.
    // Keep the user-authored text for this window, in accepted Stop order.
    internal sealed record CanceledQuestionDraftRecovery(ProjectOption Project, string ThreadId, string Text);
    private readonly Dictionary<string, Queue<CanceledQuestionDraftRecovery>> _canceledQuestionDraftRecoveries = new(StringComparer.Ordinal);

    private void RememberCanceledQuestionDraftText(ProjectOption project, string threadId, string text)
    {
        if (IsOrchestrationClosing || project is { IsArchived: true } or { IsRemote: true } ||
            !Projects.Any(item => ReferenceEquals(item, project)) || string.IsNullOrWhiteSpace(text) ||
            _archivedThreads.Contains(threadId) ||
            !Threads.Any(item => item.ThreadId == threadId && item.ProjectId == project.Id &&
                item.LocalSideChatParentId is null && item.ImportedConversation is null))
            return;
        if (!_canceledQuestionDraftRecoveries.TryGetValue(threadId, out var pending))
            _canceledQuestionDraftRecoveries[threadId] = pending = new();
        pending.Enqueue(new(project, threadId, text));
        if (ActiveThread?.ThreadId == threadId) OnPropertyChanged(nameof(HasCanceledQuestionDraftRecovery));
    }

    internal CanceledQuestionDraftRecovery? CaptureCanceledQuestionDraftRecovery()
    {
        if (IsOrchestrationClosing || IsStaticPreview || IsImportedPreview || IsOverlayOpen || IsSettingsOpen ||
            IsEditingQueuedPrompt || !CanWriteMainConversation ||
            ActiveThread is not { LocalSideChatParentId: null, ImportedConversation: null } thread ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project || project.Id != thread.ProjectId ||
            _archivedThreads.Contains(thread.ThreadId) ||
            !_canceledQuestionDraftRecoveries.TryGetValue(thread.ThreadId, out var pending) ||
            !pending.TryPeek(out var recovery) || !ReferenceEquals(recovery.Project, project))
            return null;
        return recovery;
    }

    public bool HasCanceledQuestionDraftRecovery => CaptureCanceledQuestionDraftRecovery() is not null;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsOverlayOpen) or nameof(IsSettingsOpen) or nameof(IsImportedPreview)
            or nameof(IsEditingQueuedPrompt) or nameof(CurrentProject))
            OnPropertyChanged(nameof(HasCanceledQuestionDraftRecovery));
    }

    internal void CompleteCanceledQuestionDraftRecovery(CanceledQuestionDraftRecovery receipt)
    {
        if (!ReferenceEquals(CaptureCanceledQuestionDraftRecovery(), receipt) ||
            !_canceledQuestionDraftRecoveries.TryGetValue(receipt.ThreadId, out var pending) ||
            !pending.TryPeek(out var current) || !ReferenceEquals(current, receipt))
            return;
        pending.Dequeue();
        if (pending.Count == 0) _canceledQuestionDraftRecoveries.Remove(receipt.ThreadId);
        OnPropertyChanged(nameof(HasCanceledQuestionDraftRecovery));
    }
}
