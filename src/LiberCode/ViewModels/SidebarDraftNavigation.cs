using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed record SidebarProjectDraftRow(ProjectOption Project, string DraftId, bool IsSelected, string Preview)
{
    public string AccessibleName => $"{Preview}, {UiText.T("未发送草稿")}";
}

public sealed partial class MainWindowViewModel
{
    private IReadOnlyList<SidebarProjectDraftRow> _sidebarProjectDraftRows = [];
    public IReadOnlyList<SidebarProjectDraftRow> SidebarProjectDraftRows => _sidebarProjectDraftRows;

    private void RefreshSidebarProjectDraftRows()
    {
        SidebarProjectDraftRow[] rows = [];
        if (!HasSidebarTagScope && PersistentEngine is { } store)
        {
            var visible = Projects.Where(project => !project.IsArchived && !project.IsRemote && IsProjectInSidebarScope(project.Id)).ToArray();
            IReadOnlyDictionary<string, ProjectDraftSidebarSnapshot> previews;
            try { previews = store.ReadProjectDraftSidebarPreviews(visible.Select(project => project.Id), UiText.T("助手引用")); }
            catch (DbException) { return; }
            rows = visible.Where(project => previews.TryGetValue(project.Id, out var draft) &&
                    !_sidebarDraftPromotions.ContainsKey((project.Id, draft.Revision)))
                .Select(project =>
                {
                    var draft = previews[project.Id];
                    return new SidebarProjectDraftRow(project, draft.DraftId, ActiveThread is null && DraftProject?.Id == project.Id,
                        draft.Preview.Length == 0 ? project.Name : draft.Preview);
                }).ToArray();
        }
        if (_sidebarProjectDraftRows.SequenceEqual(rows)) return;
        _sidebarProjectDraftRows = rows;
        OnPropertyChanged(nameof(SidebarProjectDraftRows));
    }

    private readonly Dictionary<(string Project, string Revision), object> _sidebarDraftPromotions = new();

    private sealed class SidebarDraftPromotion(MainWindowViewModel owner) : IDisposable
    {
        private (string Project, string Revision)? _key;

        internal void Begin(ProjectComposerDraftSnapshot? draft)
        {
            if (draft?.Revision is not { } revision) return;
            var key = (draft.ProjectId, revision);
            if (!owner._sidebarDraftPromotions.TryAdd(key, this)) return;
            _key = key;
            owner.RefreshSidebarProjectDraftRows();
        }

        public void Dispose()
        {
            if (_key is not { } key || !ReferenceEquals(owner._sidebarDraftPromotions.GetValueOrDefault(key), this))
                return;
            owner._sidebarDraftPromotions.Remove(key);
            // Re-read the current durable row after success, cancellation, or
            // a competing window's new revision; never restore old text here.
            owner.RefreshSidebarProjectDraftRows();
        }
    }

    internal sealed record SidebarNavigationTarget(string? ThreadId, SidebarProjectDraftRow? Draft);

    internal SidebarNavigationTarget[] VisibleSidebarNavigation()
    {
        if (IsSearchingThreads || IsOverlayOpen || IsModelPickerOpen) return [];
        return SidebarProjectDraftRows.Select(draft => new SidebarNavigationTarget(null, draft))
            .Concat(SidebarPresentedRecentThreads().Select(row => new SidebarNavigationTarget(row.Thread.ThreadId, null)))
            .Concat(VisibleRunningThreads.Where(row => IsRunningSectionOpen || row.IsSelected)
                .Select(row => new SidebarNavigationTarget(row.Thread.ThreadId, null)))
            .Concat(SnoozedThreads.Where(row => IsSnoozedSectionOpen || row.IsSelected)
                .Select(row => new SidebarNavigationTarget(row.Thread.ThreadId, null)))
            .Concat(VisibleSettledThreads.Where(row => IsSettledSectionOpen || row.IsSelected)
                .Select(row => new SidebarNavigationTarget(row.Thread.ThreadId, null))).ToArray();
    }

    internal SidebarNavigationTarget[] VisibleOrderableThreadNavigation()
    {
        // Keep presentation order, but never trust the ThreadRecord in a
        // retained sidebar projection for current workspace eligibility.
        var visible = VisibleRecentThreads.Select(row => (row.Thread.ThreadId, row.Thread.ProjectId)).ToHashSet();
        var current = Threads.GroupBy(thread => thread.ThreadId, StringComparer.Ordinal)
            .Where(group => group.Count() == 1 &&
                group.First() is { LocalSideChatParentId: null, ImportedConversation: null } thread &&
                visible.Contains((thread.ThreadId, thread.ProjectId)) && IsOrderableInCurrentShelf(thread) &&
                IsAvailableLocalThread(thread) && !IsSnoozed(thread))
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        return VisibleSidebarNavigation().Where(target => target.ThreadId is { } id && current.Contains(id)).ToArray();
    }

    internal Task<bool> NavigateSidebarTargetAsync(SidebarNavigationTarget target, bool fromKeyboard = false,
        Func<bool>? stillAvailable = null) =>
        SelectWorkspaceDestinationAfterDraftAsync(
            () => target.Draft is { } draft
                ? ActiveThread is null && DraftProject?.Id == draft.Project.Id
                : ActiveThread?.ThreadId == target.ThreadId,
            () =>
            {
                if (stillAvailable is not null && !stillAvailable()) return false;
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
                SelectThread(current, fromSidebar: !fromKeyboard, explicitEntry: true);
                RememberLocalStartProject(CurrentProject);
                RefreshSidebarProjectDraftRows();
                return true;
            });

    internal int CurrentSidebarNavigationIndex(SidebarNavigationTarget[] rows) =>
        Array.FindIndex(rows, candidate => ActiveThread is { } active
            ? candidate.ThreadId == active.ThreadId
            : candidate.Draft is { } draft && draft.Project.Id == DraftProject?.Id);
}
