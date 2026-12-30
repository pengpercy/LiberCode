using System.ComponentModel;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record SidebarGroupRankScope(SqliteOrchestrationEngine Store, ProjectOption Project,
        ProjectConfiguration Configuration, long Visit, string? Owner, SidebarActiveGroupState Document, SidebarActiveGroupFoldState Folds,
        SidebarActiveGroupSection[] Sections, ThreadRow[] Visible, SidebarSnoozeTarget[] Active,
        ThreadRecord[] GlobalRows, SqliteOrchestrationEngine.SidebarGroupRankOrderEntry[] GlobalRanks);

    private bool _canReorderSidebarActiveGroups;
    private ProjectOption? _sidebarGroupRankAvailabilityProject;
    public bool CanReorderSidebarActiveGroups => _canReorderSidebarActiveGroups;

    private void OnSidebarGroupRankAvailabilityChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(IsSidebarOpen) or nameof(IsSearchingThreads) or nameof(SearchQuery) or
            nameof(IsSettingsOpen) or nameof(IsOverlayOpen) or nameof(IsModelPickerOpen) or nameof(IsBatchSelection) or
            nameof(HasSidebarTagScope) or nameof(HasProjectFilter) or nameof(ActiveThread) or nameof(CurrentProject) or
            nameof(DraftProject))
            RefreshSidebarGroupRankAvailability();
    }

    private void OnSidebarRankProjectChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _sidebarGroupRankAvailabilityProject))
            RefreshSidebarGroupRankAvailability();
    }

    private void RefreshSidebarGroupRankAvailability()
    {
        if (!ReferenceEquals(CurrentProject, _sidebarGroupRankAvailabilityProject))
        {
            if (_sidebarGroupRankAvailabilityProject is { } previous)
                previous.PropertyChanged -= OnSidebarRankProjectChanged;
            _sidebarGroupRankAvailabilityProject = CurrentProject;
            if (_sidebarGroupRankAvailabilityProject is { } current)
                current.PropertyChanged += OnSidebarRankProjectChanged;
        }
        var available = ReadSidebarGroupRankScope() is not null;
        if (_canReorderSidebarActiveGroups == available) return;
        _canReorderSidebarActiveGroups = available;
        OnPropertyChanged(nameof(CanReorderSidebarActiveGroups));
    }

    private bool _applyingSidebarGroupRanks;

    internal SidebarGroupRankScope? ReadSidebarGroupRankScope()
    {
        if (_applyingSidebarGroupRanks || IsStaticPreview || IsImportedPreview || IsScheduledWorker ||
            IsOrchestrationClosing || !IsSidebarOpen || IsSearchingThreads || IsSettingsOpen ||
            IsOverlayOpen || IsModelPickerOpen || IsBatchSelection || HasSidebarTagScope ||
            PersistentEngine is not { } store || CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            !Projects.Any(item => ReferenceEquals(item, project)) || !Path.IsPathFullyQualified(project.Location) ||
            !_preferredProjectFilter.SequenceEqual(_projectFilter, StringComparer.Ordinal) ||
            _projectFilter.Length > 1 || _projectFilter.Length == 1 && _projectFilter[0] != project.Id ||
            _sidebarActiveGroups is not { Enabled: true } document || _sidebarActiveGroupFold is not { } folds ||
            !HasSidebarActiveGroupSections || Threads.Count > 4096) return null;

        // Only a complete ordinary active shelf for one local project. The
        // DB independently rechecks its *unfiltered* participants at capture
        // and commit; the current complete logical projection must also be
        // exact. Collapsed members remain in section.Rows and are never hit
        // targets or inferred from mounted member controls.
        var visible = VisibleRecentThreads.ToArray();
        var sections = SidebarActiveGroupSections.ToArray();
        if (visible.Length == 0 || !visible.SequenceEqual(RecentThreads, ReferenceEqualityComparer.Instance) ||
            visible.Any(row => !ReferenceEquals(row.Project, project)) ||
            !sections.SelectMany(section => section.Rows).SequenceEqual(visible, ReferenceEqualityComparer.Instance) ||
            sections.Any(section => section.Rows.Count == 0)) return null;

        var firstUnpinned = sections.FirstOrDefault(section => !section.Rows[0].Thread.IsPinned);
        if (firstUnpinned is null || !firstUnpinned.IsFirstUnpinnedSection ||
            sections.Count(section => section.IsFirstUnpinnedSection) != 1) return null;
        var candidates = visible.Where(row => !row.Thread.IsPinned).ToArray();
        if (candidates.Length is < 2 or > 256 ||
            candidates.Any(row => row.HasPendingTitleInput || row.CheckoutMissing || row.IsRunning ||
                row.SnoozedUntil is not null || row.Thread.ForkedFrom is not null || row.Thread.IsBorrowedWorktree ||
                _delegations.FindByChild(row.Thread.ThreadId) is not null ||
                !HasLocalActiveGroupOwner(row) || !CanBulkSnooze(row.Thread))) return null;

        var expected = Threads.Where(thread => thread.ProjectId == project.Id && !thread.IsPinned &&
            !thread.IsSettled && !_archivedThreads.Contains(thread.ThreadId)).ToArray();
        if (!expected.SequenceEqual(candidates.Select(row => row.Thread), ReferenceEqualityComparer.Instance) ||
            document.Projects.FirstOrDefault(item => item.ProjectId == project.Id) is not { } groupProject) return null;
        var membership = groupProject.Members.ToDictionary(member => member.ThreadId, member => member.GroupId,
            StringComparer.Ordinal);
        var names = groupProject.Groups.ToDictionary(group => group.Id, group => group.Name);
        var seenGroups = new HashSet<Guid>();
        foreach (var section in sections)
        {
            if (section.FoldKey is not { } key)
            {
                if (section.Name is not null || section.IsCollapsed || section.Rows.Count != 1 ||
                    membership.ContainsKey(section.Rows[0].Thread.ThreadId)) return null;
                continue;
            }
            if (section.Name is null || key.ProjectId != project.Id || !seenGroups.Add(key.GroupId) ||
                !names.TryGetValue(key.GroupId, out var name) || name != section.Name ||
                section.IsCollapsed != folds.Collapsed.Contains(key) ||
                section.Rows.Any(row => row.Thread.IsPinned || !membership.TryGetValue(row.Thread.ThreadId, out var group) ||
                    group != key.GroupId) ||
                section.Rows.Count != groupProject.Members.Count(member => member.GroupId == key.GroupId)) return null;
        }
        if (seenGroups.Count < 2 || membership.Keys.Any(id => !candidates.Any(row => row.Thread.ThreadId == id)) ||
            folds.Collapsed.Any(key => key.ProjectId == project.Id && !seenGroups.Contains(key.GroupId))) return null;

        var active = candidates.Select(row => BulkSnoozeTarget(row.Thread)).ToArray();
        long prior = (long)int.MinValue - 1;
        foreach (var row in active)
        {
            if (row.Activity is null || row.State is not { IsPinned: false, IsSettled: false, IsArchived: false,
                    SnoozedUntil: null, SettledAt: null, WorktreePath: null, SortIndex: { } rank } ||
                rank == int.MaxValue || rank <= prior) return null;
            prior = rank;
        }
        var global = Threads.ToArray();
        var ranks = global.Select(thread => new SqliteOrchestrationEngine.SidebarGroupRankOrderEntry(thread.ThreadId,
            _threadUiStates.GetValueOrDefault(thread.ThreadId)?.SortIndex)).ToArray();
        var previous = int.MinValue;
        var participants = active.Select(row => row.ThreadId).ToHashSet(StringComparer.Ordinal);
        var participantRanks = active.Select(row => row.State!.SortIndex!.Value).ToHashSet();
        var allIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rank in ranks)
        {
            var effective = rank.SortIndex ?? int.MaxValue;
            if (rank.SortIndex == int.MaxValue || effective < previous || !allIds.Add(rank.ThreadId) ||
                !participants.Contains(rank.ThreadId) && participantRanks.Contains(effective)) return null;
            previous = effective;
        }
        return new(store, project, project.Configuration, ComposerDraftVisit, ComposerContextId, document, folds,
            sections, visible, active, global, ranks);
    }

    internal bool OwnsSidebarGroupRankScope(SidebarGroupRankScope saved) =>
        ReadSidebarGroupRankScope() is { } current && ReferenceEquals(current.Store, saved.Store) &&
        ReferenceEquals(current.Project, saved.Project) && ReferenceEquals(current.Configuration, saved.Configuration) && current.Visit == saved.Visit && current.Owner == saved.Owner &&
        ReferenceEquals(current.Document, saved.Document) && ReferenceEquals(current.Folds, saved.Folds) &&
        current.Sections.SequenceEqual(saved.Sections, ReferenceEqualityComparer.Instance) &&
        current.Visible.SequenceEqual(saved.Visible, ReferenceEqualityComparer.Instance) &&
        current.Active.SequenceEqual(saved.Active) &&
        current.GlobalRows.SequenceEqual(saved.GlobalRows, ReferenceEqualityComparer.Instance) &&
        current.GlobalRanks.SequenceEqual(saved.GlobalRanks);

    internal SqliteOrchestrationEngine.SidebarGroupRankDrag? CaptureSidebarGroupRankDrag(
        SidebarGroupRankScope scope, SidebarActiveGroupSection source)
    {
        if (!OwnsSidebarGroupRankScope(scope) || !scope.Sections.Any(section => ReferenceEquals(section, source)) ||
            source.FoldKey is not { } key || source.Name is null) return null;
        var receipt = scope.Store.CaptureSidebarGroupRankDrag(scope.Project.Id, scope.Project.Location,
            scope.Document, key.GroupId, scope.Active, scope.GlobalRanks, scope.Folds.Revision, scope.Folds.Collapsed);
        if (receipt is null || OwnsSidebarGroupRankScope(scope)) return receipt;
        receipt.Dispose();
        return null;
    }

    internal sealed record SidebarGroupHeadingJoin(SidebarGroupRankScope Scope, ThreadRow Source,
        SidebarActiveGroupSection Target, SqliteOrchestrationEngine.SidebarGroupRankDrag Receipt) : IDisposable
    {
        public void Dispose() => Receipt.Dispose();
    }

    internal SidebarGroupHeadingJoin? CaptureAdjacentSidebarGroupHeadingJoin(ThreadRow source)
    {
        if (ReadSidebarGroupRankScope() is not { } scope || source.Thread.IsPinned) return null;
        var index = Array.FindIndex(scope.Sections, section => section.FoldKey is null &&
            section.Rows.Count == 1 && ReferenceEquals(section.Rows[0], source));
        if (index < 0 || index + 1 >= scope.Sections.Length ||
            scope.Sections[index + 1] is not { IsCollapsed: false, FoldKey: { } key } target)
            return null;
        var receipt = scope.Store.CaptureAdjacentSidebarGroupHeadingJoin(scope.Project.Id, scope.Project.Location,
            scope.Document, key.GroupId, source.Thread.ThreadId, scope.Active, scope.GlobalRanks,
            scope.Folds.Revision, scope.Folds.Collapsed);
        if (receipt is null) return null;
        if (!OwnsSidebarGroupRankScope(scope)) { receipt.Dispose(); return null; }
        return new(scope, source, target, receipt);
    }

    internal bool CommitAdjacentSidebarGroupHeadingJoin(SidebarGroupHeadingJoin join)
    {
        using (join)
        {
            if (!OwnsSidebarGroupRankScope(join.Scope) ||
                !join.Scope.Store.TryCommitAdjacentSidebarGroupHeadingJoin(join.Receipt, join.Source.Thread.ThreadId))
                return false;
            _sidebarActiveGroupsLoaded = false;
            RefreshSidebarActiveGroupProjection();
            return true;
        }
    }

    internal static SidebarActiveGroupSection? AdjacentOrdinaryRankTarget(SidebarGroupRankScope scope,
        SidebarActiveGroupSection source)
    {
        var from = Array.FindIndex(scope.Sections, section => ReferenceEquals(section, source));
        if (from <= 0 || source.IsCollapsed || source.Name is null || source.FoldKey is null) return null;
        var target = scope.Sections[from - 1];
        return !target.IsFirstUnpinnedSection && target.FoldKey is null && target.Name is null &&
            !target.IsCollapsed && target.Rows.Count == 1 && !target.Rows[0].Thread.IsPinned
            ? target : null;
    }

    internal bool CommitSidebarGroupRankDrag(SidebarGroupRankScope scope,
        SqliteOrchestrationEngine.SidebarGroupRankDrag receipt,
        SidebarActiveGroupSection source, SidebarActiveGroupSection target, bool atTop = false, bool beforeAdjacentOrdinary = false)
    {
        using (receipt)
        {
            if (!OwnsSidebarGroupRankScope(scope) ||
                source.FoldKey is not { } sourceKey || source.Name is null) return false;
            var targetKey = target.FoldKey;
            if (beforeAdjacentOrdinary)
            {
                if (atTop || !ReferenceEquals(AdjacentOrdinaryRankTarget(scope, source), target)) return false;
            }
            else if (atTop)
            {
                if (!target.IsFirstUnpinnedSection || target.Rows.Count == 0 || target.Rows[0].Thread.IsPinned ||
                    !ReferenceEquals(scope.Sections.FirstOrDefault(section => !section.Rows[0].Thread.IsPinned), target))
                    return false;
            }
            else if (targetKey is null || sourceKey == targetKey || target.Name is null) return false;
            var sections = scope.Sections.ToList();
            var from = sections.FindIndex(section => ReferenceEquals(section, source));
            var to = sections.FindIndex(section => ReferenceEquals(section, target));
            if (from < 0 || to < 0 || from == to) return false;
            sections.RemoveAt(from);
            sections.Insert(to, source);
            var ordered = sections.SelectMany(section => section.Rows).Where(row => !row.Thread.IsPinned)
                .Select(row => row.Thread).ToArray();
            var slots = scope.GlobalRows.Select((thread, index) => (thread, index))
                .Where(item => scope.Active.Any(row => row.ThreadId == item.thread.ThreadId))
                .Select(item => item.index).ToArray();
            if (ordered.Length != slots.Length || ordered.Length != scope.Active.Length) return false;

            var changes = new Dictionary<string, int>(StringComparer.Ordinal);
            var planned = (ThreadRecord[])scope.GlobalRows.Clone();
            for (var i = 0; i < ordered.Length; i++)
            {
                planned[slots[i]] = ordered[i];
                if (!ReferenceEquals(ordered[i], scope.GlobalRows[slots[i]]))
                    changes.Add(ordered[i].ThreadId, scope.Active[i].State!.SortIndex!.Value);
            }
            if (changes.Count == 0 ||
                !scope.GlobalRows.OrderBy(thread => changes.TryGetValue(thread.ThreadId, out var rank)
                    ? rank : _threadUiStates.GetValueOrDefault(thread.ThreadId)?.SortIndex ?? int.MaxValue)
                    .SequenceEqual(planned, ReferenceEqualityComparer.Instance) ||
                !OwnsSidebarGroupRankScope(scope)) return false;

            var written = beforeAdjacentOrdinary
                ? scope.Store.TryCommitSidebarGroupRankDragBeforeAdjacentOrdinary(receipt, target.Rows[0].Thread.ThreadId)
                : atTop ? scope.Store.TryCommitSidebarGroupRankDragAtTop(receipt)
                : scope.Store.TryCommitSidebarGroupRankDrag(receipt, targetKey!.GroupId);
            if (written is null) return false;
            // Core has committed the rank-only CAS. Its returned map is
            // authoritative; apply its actual participant permutation rather
            // than returning a failed result after persistence has succeeded.
            var confirmed = scope.Active.OrderBy(row => written.TryGetValue(row.ThreadId, out var rank)
                ? rank : row.State!.SortIndex!.Value).Select(row => row.ThreadId).ToArray();
            var occupants = scope.Active.Select(row => row.ThreadId).ToArray();
            var occupantSlots = occupants.Select((id, index) => (id, index))
                .ToDictionary(item => item.id, item => item.index, StringComparer.Ordinal);
            var swaps = new List<(int Left, int Right)>();
            // This is a permutation of the same participant IDs, so every
            // destination has an existing slot before any observable move.
            for (var i = 0; i < confirmed.Length; i++)
            {
                var other = occupantSlots[confirmed[i]];
                if (i == other) continue;
                (occupants[i], occupants[other]) = (occupants[other], occupants[i]);
                occupantSlots[occupants[i]] = i;
                occupantSlots[occupants[other]] = other;
                swaps.Add((slots[i], slots[other]));
            }

            _applyingSidebarGroupRanks = true;
            try
            {
                foreach (var row in scope.Active)
                    if (written.TryGetValue(row.ThreadId, out var rank))
                        _threadUiStates[row.ThreadId] = row.State! with { SortIndex = rank };

                // Transpose only existing participant objects, keeping the
                // outsider slots intact after each swap. No replacement/lifecycle.
                foreach (var (left, right) in swaps)
                {
                    Threads.Move(right, left);
                    Threads.Move(left + 1, right);
                }
            }
            finally { _applyingSidebarGroupRanks = false; }
            if (_sidebarUnpinClaim is { } unpin && written.ContainsKey(unpin.Thread.ThreadId))
                SetSidebarUnpinClaim(null);
            UpdateThreadRows();
            return true;
        }
    }
}
