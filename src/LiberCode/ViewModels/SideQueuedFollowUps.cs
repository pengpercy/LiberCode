using System.ComponentModel;
using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record SideQueuedFollowUpOwner(string Parent, string Project, string Child, long Visit);
    private SideQueuedFollowUpOwner? _sideQueuedFollowUpOwner;
    private LocalSideQueuedFollowUpPreview _sideQueuedFollowUpPreview = LocalSideQueuedFollowUpPreview.Empty;

    public IReadOnlyList<LocalSideQueuedFollowUp> SideQueuedFollowUps => _sideQueuedFollowUpPreview.Rows;
    public bool HasSideQueuedFollowUps => SideQueuedFollowUps.Count != 0;
    public bool HasMoreSideQueuedFollowUps => _sideQueuedFollowUpPreview.HasMore;

    private SideQueuedFollowUpOwner? CurrentSideQueuedFollowUpOwner() =>
        !IsOrchestrationClosing && !IsStaticPreview && !IsImportedPreview && !IsViewingNativeAgent && !IsScheduledWorker &&
        IsRightPanelOpen && IsSideThreadTab &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { ImportedConversation: null, LocalSideChatParentId: null } parent &&
        CurrentSideThread is { ImportedConversation: null } child &&
        child.LocalSideChatParentId == parent.ThreadId &&
        project.Id == parent.ProjectId && child.ProjectId == parent.ProjectId &&
        !_archivedThreads.Contains(parent.ThreadId) && !_archivedThreads.Contains(child.ThreadId)
            ? new(parent.ThreadId, project.Id, child.ThreadId, ComposerDraftVisit) : null;

    private void OnSideQueuedFollowUpScopeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ActiveThread) or nameof(SideThread) or nameof(CurrentProject) or
            nameof(ActiveRightPanelTab) or nameof(IsRightPanelOpen) or nameof(ComposerDraftVisit) or nameof(IsViewingNativeAgent))
            RefreshSideQueuedFollowUps(force: false);
    }

    private void NotifySideQueuedFollowUps(string threadId)
    {
        if (SideThread?.ThreadId == threadId) RefreshSideQueuedFollowUps(force: true);
    }

    private void RefreshSideQueuedFollowUps(bool force)
    {
        var owner = CurrentSideQueuedFollowUpOwner();
        if (owner is null) { ResetSideQueuedFollowUps(); return; }
        if (!force && owner == _sideQueuedFollowUpOwner) return;
        var preview = LocalSideQueuedFollowUpPreview.Empty;
        try
        {
            if (PersistentEngine is { } store)
                preview = store.ReadLocalSideQueuedFollowUps(owner.Parent, owner.Project, owner.Child);
        }
        catch (DbException) { }
        catch (System.Text.Json.JsonException) { }
        // No receipt or control from a retired child survives a scope change.
        if (CurrentSideQueuedFollowUpOwner() != owner) { ResetSideQueuedFollowUps(); return; }
        _sideQueuedFollowUpOwner = owner;
        SetSideQueuedFollowUps(preview);
    }

    private void ResetSideQueuedFollowUps()
    {
        _sideQueuedFollowUpOwner = null;
        SetSideQueuedFollowUps(LocalSideQueuedFollowUpPreview.Empty);
    }

    private void SetSideQueuedFollowUps(LocalSideQueuedFollowUpPreview preview)
    {
        if (_sideQueuedFollowUpPreview.HasMore == preview.HasMore &&
            _sideQueuedFollowUpPreview.Rows.SequenceEqual(preview.Rows)) return;
        _sideQueuedFollowUpPreview = preview;
        OnPropertyChanged(nameof(SideQueuedFollowUps));
        OnPropertyChanged(nameof(HasSideQueuedFollowUps));
        OnPropertyChanged(nameof(HasMoreSideQueuedFollowUps));
    }
}
