using System.Data.Common;
using LiberCode.Core.Composer;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal string? PromptShareTargetId =>
        !IsStaticPreview && !IsImportedPreview && PersistentEngine is not null &&
        !IsBrowsingComposerHistory && !_creatingThread && !IsSavingCurrentComposerQueue && _composerImports == 0 &&
        !HasPendingPreviewAction && !IsOverlayOpen && !IsModelPickerOpen && ActiveThread is { } thread && !_archivedThreads.Contains(thread.ThreadId) &&
        CurrentProject is { IsArchived: false, IsRemote: false }
            ? thread.ThreadId : null;

    internal PromptShareDraftStatus ApplyComposerPromptShare(PromptShareDraftReview review)
    {
        if (PromptShareTargetId is not { } id || PersistentEngine is not { } store)
            return PromptShareDraftStatus.DestinationChanged;
        try
        {
            var status = store.ApplyPromptShareDraft(review, PromptShareDraftChoice.ApplyToDraft,
                new(id, ComposerText, ReplyDraft is not null, Attachments.Count > 0));
            if (status == PromptShareDraftStatus.Applied)
            {
                _composerTextDraftRetries.Remove(id);
                SetComposerDraftFields(review.Preview.Body, null, persist: false);
                DismissComposerSuggestions();
            }
            return status;
        }
        catch (DbException)
        {
            return PromptShareDraftStatus.DestinationUnavailableOrOccupied;
        }
    }
}
