using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record SidebarArchiveClaim(string ThreadId, string ProjectId, ThreadUiState ArchivedState,
        string ArchiveToken, bool ReturnToThread, long SelectionVersion, int SelectionRequest, string? DraftProjectId);

    private SidebarArchiveClaim? _sidebarArchiveClaim;
    private long _sidebarArchiveSelectionVersion;
    private bool _sidebarArchiveUndoBusy;

    public bool HasSidebarArchiveUndo => _sidebarArchiveClaim is not null;
    public string SidebarArchiveNotice => UiText.T(_sidebarArchiveUndoBusy
        ? "无法撤销归档，请重试。" : "会话已归档");


    internal void ArchiveSidebarThreads(IReadOnlyList<ThreadRecord> threads)
    {
        var target = threads.Count == 1 ? Threads.FirstOrDefault(item => item.ThreadId == threads[0].ThreadId) : null;
        var wasArchived = target is not null && _archivedThreads.Contains(target.ThreadId);
        var returnToTarget = target is not null && ActiveThread?.ThreadId == target.ThreadId;
        var local = target is not null && Projects.Any(project => project.Id == target.ProjectId && !project.IsRemote);
        string? token = null;
        RemoveThreads(threads, archive: true, onSidebarArchive: local && PersistentEngine is not null
            ? captured => token = captured : null);
        // Multi-row archives keep their existing behavior. Only a newly archived, durable
        // local row can acquire the single Undo action.
        if (target is not null && !wasArchived && _archivedThreads.Contains(target.ThreadId) &&
            token is not null && _threadUiStates.GetValueOrDefault(target.ThreadId) is { IsArchived: true } archived)
        {
            _sidebarArchiveClaim = new(target.ThreadId, target.ProjectId, archived, token, returnToTarget,
                _sidebarArchiveSelectionVersion, _threadSelectionRequest, DraftProject?.Id);
            SetSidebarArchiveUndoBusy(false);
            OnPropertyChanged(nameof(HasSidebarArchiveUndo));
        }
    }

    [RelayCommand]
    private void DismissSidebarArchiveUndo()
    {
        if (_sidebarArchiveClaim is null) return;
        _sidebarArchiveClaim = null;
        SetSidebarArchiveUndoBusy(false);
        OnPropertyChanged(nameof(HasSidebarArchiveUndo));
    }

    [RelayCommand]
    private async Task UndoSidebarArchiveAsync()
    {
        if (_sidebarArchiveClaim is not { } claim) return;
        if (PersistentEngine is not { } store || !_archivedThreads.Contains(claim.ThreadId) ||
            _threadUiStates.GetValueOrDefault(claim.ThreadId) != claim.ArchivedState ||
            Threads.FirstOrDefault(thread => thread.ThreadId == claim.ThreadId && thread.ProjectId == claim.ProjectId) is not { } target)
        {
            DismissSidebarArchiveUndo();
            return;
        }
        try
        {
            if (!store.TryUndoSidebarThreadArchive(claim.ThreadId, claim.ProjectId, claim.ArchivedState, claim.ArchiveToken))
            {
                DismissSidebarArchiveUndo();
                return;
            }
        }
        catch (DbException)
        {
            // Keep this exact offer for an explicit retry. The next click
            // must still pass the durable identity and full state predicates.
            SetSidebarArchiveUndoBusy(true);
            return;
        }
        DismissSidebarArchiveUndo();

        _archivedThreads.Remove(claim.ThreadId);
        _threadUiStates[claim.ThreadId] = claim.ArchivedState with
        {
            IsArchived = false, SettledAt = claim.ArchivedState.IsSettled ? claim.ArchivedState.SettledAt : null
        };
        UpdateThreadRows();
        // The existing successful restore may leave this exact active owner
        // selected. Retire only its passive Contents denial; never reschedule.
        if (_archivedContentsDenial is { } denial && denial.Thread.ThreadId == claim.ThreadId)
            RefreshArchivedContentsDenial();
        // Wait for the archive restore to persist and for the restored row to rejoin
        // the current projection before switching. Later destinations always win.
        if (!claim.ReturnToThread || claim.SelectionRequest != _threadSelectionRequest || !CanReturn()) return;
        await SelectWorkspaceDestinationAfterDraftAsync(() => ActiveThread?.ThreadId == claim.ThreadId, () =>
        {
            if (!CanReturn()) return false;
            SelectThread(target, fromSidebar: true);
            return true;
        });

        bool CanReturn() => _sidebarArchiveSelectionVersion == claim.SelectionVersion &&
            DraftProject?.Id == claim.DraftProjectId && _sidebarArchiveClaim is null && !IsSearchingThreads &&
            RecentThreads.Concat(RunningThreads).Concat(SettledThreads).Any(row =>
                row.Thread.ThreadId == claim.ThreadId && row.Thread.ProjectId == claim.ProjectId);
    }
    private void SetSidebarArchiveUndoBusy(bool value)
    {
        if (_sidebarArchiveUndoBusy == value) return;
        _sidebarArchiveUndoBusy = value;
        OnPropertyChanged(nameof(SidebarArchiveNotice));
    }
}
