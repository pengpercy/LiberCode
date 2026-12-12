using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private ProjectOption? _draftMoveDestination;

    [RelayCommand]
    private void MoveProjectComposerDraft(ProjectOption? destination)
    {
        if (PersistentEngine is not { } store || ActiveThread is not null ||
            DraftProject is not { IsRemote: false, IsArchived: false } source ||
            destination is not { IsRemote: false, IsArchived: false } || destination.Id == source.Id ||
            !Projects.Contains(destination) || !Projects.Contains(source) ||
            ProjectWorkspace.PathComparer.Equals(source.Location, destination.Location) ||
            !Path.IsPathFullyQualified(source.Location) || !Path.IsPathFullyQualified(destination.Location) ||
            _creatingThread || IsSavingCurrentComposerQueue || ComposerImportInProgress() || IsRecordingVoice ||
            ReplyDraft is not null || ComposerText.Length == 0 && Attachments.Count == 0) return;
        if (CurrentSelection() is not { } selected || !ProvidersForProject(destination).Any(provider =>
            provider.InstanceId == selected.InstanceId && provider.Driver == selected.Driver &&
            HasUsablePickerModels(provider) && FindPickerModel(provider, selected.ModelId) is not null))
        {
            AttachmentFeedback = UiText.T("目标项目无法使用当前模型，原草稿未移动。");
            return;
        }

        try
        {
            var destinationContext = ProjectDraftKey(destination.Id);
            // Only ask whether a destination slot exists; its draft contents
            // are not needed to decide and must not be loaded by a move.
            if (store.IsProjectComposerDraftOccupied(destination.Id) ||
                _drafts.GetValueOrDefault(destinationContext) is { Length: > 0 } ||
                _draftAttachments.GetValueOrDefault(destinationContext) is { Length: > 0 } ||
                _replyDrafts.ContainsKey(destinationContext))
            {
                AttachmentFeedback = UiText.T("目标项目已有草稿，没有覆盖。");
                return;
            }
            FlushComposerTextDraft();
            var files = CachedDraftAttachments();
            if (files.Length != Attachments.Count || store.ReadProjectComposerDraft(source.Id) is not { } ready ||
                ready.Body != ComposerText || !ready.Attachments.SequenceEqual(files) ||
                ready.Revision != _projectComposerDraftRevisions.GetValueOrDefault(source.Id) ||
                store.ReadProjectComposerDraftIdentity(source.Id) is not { } identity ||
                !store.MoveProjectComposerDraft(source.Id, source.Location, destination.Id, destination.Location,
                    identity.DraftId, ready.Revision, selected))
            {
                AttachmentFeedback = UiText.T("草稿或项目已变化，没有移动或覆盖草稿。");
                return;
            }

            // OpenProjectDraft normally remembers the departing editor; after
            // a successful durable move it must not cache a second copy.
            InvalidateComposerVoice();
            SetComposerDraftFields("", null, persist: false, files: []);
            ForgetCachedProjectDraft(source.Id);
            ForgetCachedProjectDraft(destination.Id);
            RememberProjectComposerRevision(source.Id, null);
            DraftMoveDestination = null;
            _projectDraftWorktrees.Remove(destination.Id);
            _projectDraftWorktrees.Remove(source.Id);
            OpenProjectDraft(destination);
            ForgetCachedProjectDraft(source.Id);
        }
        catch (DbException) { AttachmentFeedback = UiText.T("未能移动草稿，请重试。"); }
    }

    private void ForgetCachedProjectDraft(string projectId)
    {
        var key = ProjectDraftKey(projectId);
        _drafts.Remove(key);
        _draftAttachments.Remove(key);
        _replyDrafts.Remove(key);
    }

    private ModelSelection? ReadMovedProjectDraftModel(string projectId)
    {
        try { return PersistentEngine?.ReadProjectComposerDraftIdentity(projectId)?.Model; }
        catch (DbException) { return null; }
    }
}
