using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ComposerHistoryEntry? _composerHistoryPosition;
    private bool _applyingComposerHistory;

    internal bool IsBrowsingComposerHistory => _composerHistoryPosition is not null;
    internal bool CanBrowseComposerHistory => ActiveThread is not null && !_creatingThread && !IsSavingCurrentComposerQueue &&
        _composerImports == 0 && !HasPendingPreviewAction && Attachments.Count == 0 && ReplyDraft is null &&
        (ComposerText.Length == 0 || _composerHistoryPosition?.Text == ComposerText);

    internal bool TryRecallComposerPrompt(bool backward)
    {
        if (!CanBrowseComposerHistory || ActiveThread is not { } thread ||
            !ComposerPromptHistory.TryStep(thread.Turns, _composerHistoryPosition, backward, out var next))
            return false;

        _composerHistoryPosition = next;
        ApplyComposerHistoryText(next?.Text ?? "");
        DismissComposerSuggestions();
        return true;
    }

    private void LeaveComposerHistory()
    {
        if (!IsBrowsingComposerHistory) return;
        _composerHistoryPosition = null;
        ApplyComposerHistoryText("");
    }

    private void ApplyComposerHistoryText(string text)
    {
        // Only a typed edit, new attachment/reply or explicit submit adopts a
        // recalled prompt. Browsing alone must not create a durable draft.
        _applyingComposerHistory = true;
        try { ComposerText = text; }
        finally { _applyingComposerHistory = false; }
    }
}
