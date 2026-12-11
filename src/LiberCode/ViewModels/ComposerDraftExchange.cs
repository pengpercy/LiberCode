using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record DraftExchangeOwner(string Project, string Thread, long Visit);

    internal ComposerQueueFiles? DraftExchangeFiles => PersistentEngine?.QueuedFiles;

    internal DraftExchangeOwner? GetDraftExchangeOwner(bool importing, ComposerImport? owned = null)
    {
        if (IsStaticPreview || IsImportedPreview || PersistentEngine is null || IsBrowsingComposerHistory ||
            _creatingThread || IsSavingCurrentComposerQueue || (_composerImport is not null && !ReferenceEquals(_composerImport, owned)) ||
            HasPendingPreviewAction || IsOverlayOpen || IsModelPickerOpen || ActiveThread is not { } thread ||
            _archivedThreads.Contains(thread.ThreadId) || CurrentProject is not { IsArchived: false, IsRemote: false } project ||
            thread.ProjectId != project.Id || ReplyDraft is not null ||
            (importing ? (ComposerText.Length > 0 || Attachments.Count > 0) : (ComposerText.Length == 0 && Attachments.Count == 0)))
            return null;
        return new(project.Id, thread.ThreadId, _composerDraftVisit);
    }

    internal ComposerDraftExchangePackage? CaptureDraftExchange(DraftExchangeOwner owner, ComposerImport import)
    {
        if (GetDraftExchangeOwner(false, import) != owner) return null;
        var files = CachedDraftAttachments();
        if (files.Length != Attachments.Count) return null;
        return new(1, owner.Project, owner.Thread, ComposerText, files);
    }

    internal bool ApplyDraftExchange(DraftExchangeOwner owner, ComposerImport import, ComposerDraftExchangePackage package)
    {
        import.Token.ThrowIfCancellationRequested();
        if (GetDraftExchangeOwner(true, import) != owner || PersistentEngine is not { } store ||
            package.ProjectId != owner.Project || package.ThreadId != owner.Thread ||
            package.Attachments.Any(file => !store.QueuedFiles.Exists(file)) ||
            !store.TryImportEmptyComposerDraft(owner.Project, owner.Thread, package.Body, package.Attachments)) return false;
        ClearPendingStashEdit(owner.Thread);
        _composerTextDraftRetries.Remove(owner.Thread);
        SetComposerDraftFields(package.Body, null, persist: false,
            files: package.Attachments.Select(file => ComposerAttachment.FromQueue(store.QueuedFiles, file)).ToArray());
        DismissComposerSuggestions();
        return true;
    }
}
