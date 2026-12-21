using System.Data.Common;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record SidebarActiveGroupSection(string? Name, IReadOnlyList<ThreadRow> Rows);
internal sealed record SidebarActiveGroupMenu(ThreadRow Row, long Visit, SidebarActiveGroupState State, Guid? CurrentGroup);

public sealed partial class MainWindowViewModel
{
    private bool _sidebarActiveGroupsLoaded;
    private SidebarActiveGroupState? _sidebarActiveGroups;
    private IReadOnlyList<SidebarActiveGroupSection> _sidebarActiveGroupSections = [];
    public IReadOnlyList<SidebarActiveGroupSection> SidebarActiveGroupSections => _sidebarActiveGroupSections;
    public bool HasSidebarActiveGroupSections => _sidebarActiveGroupSections.Count != 0;

    internal SidebarActiveGroupMenu? CaptureSidebarActiveGroupMenu(ThreadRow row)
    {
        if (!CanGroupSidebarActiveRow(row) || PersistentEngine is not { } store) return null;
        try
        {
            if (!SidebarActiveGroupDocument.TryRead(store.ReadSetting(SidebarActiveGroupDocument.Key), out var state)) return null;
            if (_sidebarActiveGroups?.Revision != state.Revision)
            {
                _sidebarActiveGroupsLoaded = true;
                _sidebarActiveGroups = state;
                RefreshSidebarActiveGroupProjection();
            }
            var project = state.Projects.FirstOrDefault(item => item.ProjectId == row.Thread.ProjectId);
            var member = project?.Members.FirstOrDefault(item => item.ThreadId == row.Thread.ThreadId);
            return new(row, ComposerDraftVisit, state, member?.GroupId);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal bool SetSidebarActiveGroupsEnabled(SidebarActiveGroupMenu menu, bool enabled) =>
        ApplySidebarActiveGroups(menu, raw => SidebarActiveGroupDocument.SetEnabled(raw, menu.State.Revision, enabled));

    internal bool AssignSidebarActiveGroup(SidebarActiveGroupMenu menu, string? requestedName, Guid? exactDestination = null) =>
        ApplySidebarActiveGroups(menu, raw => SidebarActiveGroupDocument.Move(raw, menu.State.Revision,
            menu.Row.Thread.ProjectId, menu.Row.Thread.ThreadId, menu.CurrentGroup, requestedName, exactDestination));

    private bool ApplySidebarActiveGroups(SidebarActiveGroupMenu menu, Func<string?, string?> transform)
    {
        if (PersistentEngine is not { } store || menu.Visit != ComposerDraftVisit ||
            !CanGroupSidebarActiveRow(menu.Row)) return false;
        try
        {
            if (!store.TryTransformSetting(SidebarActiveGroupDocument.Key, raw =>
                menu.Visit == ComposerDraftVisit && CanGroupSidebarActiveRow(menu.Row) ? transform(raw) : null,
                timeoutSeconds: 1)) return false;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return false; }
        _sidebarActiveGroupsLoaded = false;
        RefreshSidebarActiveGroupProjection();
        return true;
    }

    private bool CanGroupSidebarActiveRow(ThreadRow row)
    {
        return !IsStaticPreview && !IsOrchestrationClosing && !IsScheduledWorker && PersistentEngine is not null &&
            !IsSearchingThreads && HasLocalActiveGroupOwner(row) &&
            VisibleRecentThreads.Any(current => ReferenceEquals(current, row));
    }

    private bool HasLocalActiveGroupOwner(ThreadRow row)
    {
        var thread = row.Thread;
        return !row.Project.IsRemote && !row.Project.IsArchived && row.Project.Location.Length > 0 &&
            row.Project.Id == thread.ProjectId && Projects.Any(project => ReferenceEquals(project, row.Project)) &&
            !row.IsRunning && !row.CheckoutMissing && row.SnoozedUntil is null &&
            !thread.IsPinned && !thread.IsSettled && !_archivedThreads.Contains(thread.ThreadId) &&
            thread.ImportedConversation is null && thread.LocalSideChatParentId is null &&
            _delegations.FindByChild(thread.ThreadId) is null;
    }

    private void RefreshSidebarActiveGroupProjection()
    {
        if (!_sidebarActiveGroupsLoaded)
        {
            _sidebarActiveGroupsLoaded = true;
            _sidebarActiveGroups = null;
            try
            {
                if (!IsStaticPreview && PersistentEngine is { } store &&
                    SidebarActiveGroupDocument.TryRead(store.ReadSetting(SidebarActiveGroupDocument.Key), out var saved))
                    _sidebarActiveGroups = saved;
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { }
        }

        if (_sidebarActiveGroups is not { Enabled: true, Projects.Length: > 0 } state)
        {
            SetSidebarActiveGroupProjection([]);
            return;
        }
        var memberships = new Dictionary<(string ProjectId, string ThreadId), SidebarActiveGroup>();
        foreach (var project in state.Projects)
        {
            var groups = project.Groups.ToDictionary(group => group.Id);
            foreach (var member in project.Members)
                memberships[(project.ProjectId, member.ThreadId)] = groups[member.GroupId];
        }

        var named = new Dictionary<(string ProjectId, Guid GroupId), (string Name, List<ThreadRow> Rows)>();
        var groupByRow = new Dictionary<ThreadRow, (string ProjectId, Guid GroupId)>(ReferenceEqualityComparer.Instance);
        foreach (var row in VisibleRecentThreads)
        {
            // The existing shelf and filters remain authoritative; only their
            // real rows can appear in a section. This is not a membership write.
            if (!HasLocalActiveGroupOwner(row) || !memberships.TryGetValue((row.Thread.ProjectId, row.Thread.ThreadId), out var group)) continue;
            var key = (row.Thread.ProjectId, group.Id);
            if (!named.TryGetValue(key, out var display))
                named[key] = display = (group.Name, []);
            display.Rows.Add(row);
            groupByRow.Add(row, key);
        }

        if (named.Count == 0)
        {
            SetSidebarActiveGroupProjection([]);
            return;
        }

        var sections = new List<SidebarActiveGroupSection>();
        var shown = new HashSet<(string ProjectId, Guid GroupId)>();
        foreach (var row in VisibleRecentThreads)
        {
            if (!groupByRow.TryGetValue(row, out var key))
                sections.Add(new(null, [row]));
            else if (shown.Add(key))
            {
                var group = named[key];
                sections.Add(new(group.Name, group.Rows));
            }
        }
        SetSidebarActiveGroupProjection(sections);
    }

    private void SetSidebarActiveGroupProjection(IReadOnlyList<SidebarActiveGroupSection> sections)
    {
        if (_sidebarActiveGroupSections.Count == sections.Count &&
            _sidebarActiveGroupSections.Zip(sections).All(pair => pair.First.Name == pair.Second.Name &&
                pair.First.Rows.SequenceEqual(pair.Second.Rows, ReferenceEqualityComparer.Instance)))
            return;
        _sidebarActiveGroupSections = sections;
        OnPropertyChanged(nameof(SidebarActiveGroupSections));
        OnPropertyChanged(nameof(HasSidebarActiveGroupSections));
    }
}
