using System.Data.Common;

namespace LiberCode.ViewModels;

public sealed record SidebarProjectDraftRow(ProjectOption Project, string DraftId, bool IsSelected);

public sealed partial class MainWindowViewModel
{
    private IReadOnlyList<SidebarProjectDraftRow> _sidebarProjectDraftRows = [];
    public IReadOnlyList<SidebarProjectDraftRow> SidebarProjectDraftRows => _sidebarProjectDraftRows;

    private void RefreshSidebarProjectDraftRows()
    {
        SidebarProjectDraftRow[] rows = [];
        if (!HasSidebarTagScope && PersistentEngine is { } store)
        {
            Dictionary<string, string> locations;
            try { locations = store.ReadProjectComposerDraftLocations(); }
            catch (DbException) { return; }
            rows = Projects.Where(project => !project.IsArchived && !project.IsRemote && IsProjectInSidebarScope(project.Id))
                .Where(project => locations.ContainsKey(project.Id))
                .Select(project => new SidebarProjectDraftRow(project, locations[project.Id],
                    ActiveThread is null && DraftProject?.Id == project.Id)).ToArray();
        }
        if (_sidebarProjectDraftRows.SequenceEqual(rows)) return;
        _sidebarProjectDraftRows = rows;
        OnPropertyChanged(nameof(SidebarProjectDraftRows));
    }

    internal sealed record SidebarNavigationTarget(string? ThreadId, SidebarProjectDraftRow? Draft);

    internal SidebarNavigationTarget[] VisibleSidebarNavigation()
    {
        if (IsSearchingThreads || IsOverlayOpen || IsModelPickerOpen) return [];
        return SidebarProjectDraftRows.Select(draft => new SidebarNavigationTarget(null, draft))
            .Concat(RecentThreads.Select(row => new SidebarNavigationTarget(row.Thread.ThreadId, null)))
            .Concat(VisibleRunningThreads.Where(row => IsRunningSectionOpen || row.IsSelected)
                .Select(row => new SidebarNavigationTarget(row.Thread.ThreadId, null)))
            .Concat(VisibleSettledThreads.Where(row => IsSettledSectionOpen || row.IsSelected)
                .Select(row => new SidebarNavigationTarget(row.Thread.ThreadId, null))).ToArray();
    }

    internal Task<bool> NavigateSidebarTargetAsync(SidebarNavigationTarget target, bool fromKeyboard = false) =>
        SelectWorkspaceDestinationAfterDraftAsync(
            () => target.Draft is { } draft
                ? ActiveThread is null && DraftProject?.Id == draft.Project.Id
                : ActiveThread?.ThreadId == target.ThreadId,
            () =>
            {
                if (target.Draft is { } draft)
                {
                    RefreshSidebarProjectDraftRows();
                    if (!VisibleSidebarNavigation().Any(row => row.Draft is { } visibleDraft && visibleDraft.DraftId == draft.DraftId &&
                        visibleDraft.Project.Id == draft.Project.Id)) return false;
                    OpenProjectDraft(draft.Project);
                    RefreshSidebarProjectDraftRows();
                    return true;
                }
                if (target.ThreadId is not { } id || !VisibleSidebarNavigation().Any(row => row.ThreadId == id) ||
                    Threads.FirstOrDefault(thread => thread.ThreadId == id) is not { } current) return false;
                SelectThread(current, fromSidebar: !fromKeyboard);
                RefreshSidebarProjectDraftRows();
                return true;
            });

    internal int CurrentSidebarNavigationIndex(SidebarNavigationTarget[] rows) =>
        Array.FindIndex(rows, candidate => ActiveThread is { } active
            ? candidate.ThreadId == active.ThreadId
            : candidate.Draft is { } draft && draft.Project.Id == DraftProject?.Id);
}
