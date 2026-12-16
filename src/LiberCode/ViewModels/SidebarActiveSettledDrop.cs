using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record ActiveSettledDrag(ThreadRow Source, ThreadRow[] Lane, ThreadUiState?[] States,
        string? SavedOrder, long Visit, string? Owner);
    internal sealed record ActiveSettledPlacement(ActiveSettledDrag Origin, ThreadRow Target, bool After, string[] Order);
    private readonly Dictionary<string, string> _manualSettledOrder = new(StringComparer.Ordinal);

    private void LoadManualSettledOrder(SqliteOrchestrationEngine store)
    {
        _manualSettledOrder.Clear();
        foreach (var (project, order) in store.ReadSidebarManualSettledOrders())
            _manualSettledOrder[project] = order;
    }

    // The drop geometry describes a complete native shelf. An offscreen page
    // boundary or mixed/pinned destination must not be previewed as if complete.
    private bool OwnsCompleteSettledDropLane(string project) =>
        IsSettledSectionOpen && SettledThreads.Count < _settledLimit && !CanShowMoreSettled &&
        SettledThreads.All(row => row.Project.Id == project && !row.Project.IsRemote && !row.Thread.IsPinned);

    private void ApplyManualSettledOrder(List<ThreadRow> rows)
    {
        foreach (var (project, saved) in _manualSettledOrder)
        {
            var ids = saved.Split('\n');
            var order = ids.Select((id, index) => (id, index)).DistinctBy(x => x.id)
                .ToDictionary(x => x.id, x => x.index, StringComparer.Ordinal);
            var slots = Enumerable.Range(0, rows.Count).Where(index =>
                rows[index].Project.Id == project && !rows[index].Project.IsRemote &&
                !rows[index].Thread.IsPinned && order.ContainsKey(rows[index].Thread.ThreadId)).ToArray();
            var arranged = slots.Select(index => rows[index]).OrderBy(row => order[row.Thread.ThreadId]).ToArray();
            for (var i = 0; i < slots.Length; i++) rows[slots[i]] = arranged[i];
        }
    }

    internal ActiveSettledDrag? CaptureActiveSettledDrag(ThreadRow source)
    {
        if (PersistentEngine is null || IsStaticPreview || source.Thread.IsPinned ||
            !OwnsCompleteSettledDropLane(source.Thread.ProjectId) ||
            !CanPlacePinDragRow(source) || !VisibleRecentThreads.Any(row => ReferenceEquals(row, source))) return null;
        var lane = SettledThreads.Where(row => row.Thread.ProjectId == source.Thread.ProjectId &&
            !row.Project.IsRemote && !row.Thread.IsPinned).ToArray();
        if (lane.Length is < 1 or > 511 || lane.Any(row => !CanPlacePinDragRow(row, settled: true))) return null;
        return new(source, lane, lane.Prepend(source).Select(row =>
            _threadUiStates.GetValueOrDefault(row.Thread.ThreadId)).ToArray(),
            _manualSettledOrder.GetValueOrDefault(source.Thread.ProjectId), ComposerDraftVisit, ComposerContextId);
    }

    private bool ActiveSettledDragStillCurrent(ActiveSettledDrag origin, ThreadRow target) =>
        origin.Visit == ComposerDraftVisit && origin.Owner == ComposerContextId &&
        OwnsCompleteSettledDropLane(origin.Source.Thread.ProjectId) &&
        VisibleRecentThreads.Any(row => ReferenceEquals(row, origin.Source)) &&
        VisibleSettledThreads.Any(row => ReferenceEquals(row, target)) &&
        origin.Lane.Any(row => ReferenceEquals(row, target)) &&
        CanPlacePinDragRow(origin.Source) && !origin.Source.Thread.IsPinned &&
        origin.Lane.All(row => CanPlacePinDragRow(row, settled: true) && !row.Thread.IsPinned) &&
        SettledThreads.Where(row => row.Thread.ProjectId == origin.Source.Thread.ProjectId &&
            !row.Project.IsRemote && !row.Thread.IsPinned).SequenceEqual(origin.Lane, ReferenceEqualityComparer.Instance) &&
        origin.Lane.Prepend(origin.Source).Select(row => _threadUiStates.GetValueOrDefault(row.Thread.ThreadId))
            .SequenceEqual(origin.States) && _manualSettledOrder.GetValueOrDefault(origin.Source.Thread.ProjectId) == origin.SavedOrder;

    internal ActiveSettledPlacement? PlanActiveToSettled(ActiveSettledDrag origin, ThreadRow target, bool after)
    {
        if (!ActiveSettledDragStillCurrent(origin, target)) return null;
        var next = origin.Lane.Select(row => row.Thread.ThreadId).ToList();
        next.Insert(Array.IndexOf(origin.Lane, target) + (after ? 1 : 0), origin.Source.Thread.ThreadId);
        return new(origin, target, after, next.ToArray());
    }

    internal bool CommitActiveToSettled(ActiveSettledPlacement placement)
    {
        var origin = placement.Origin;
        if (PersistentEngine is not { } store || !ActiveSettledDragStillCurrent(origin, placement.Target)) return false;
        var source = origin.Source.Thread;
        var now = DateTimeOffset.UtcNow;
        var next = string.Join('\n', placement.Order);
        var states = origin.Lane.Prepend(origin.Source)
            .Select((row, i) => new SidebarPinDropState(row.Thread, origin.States[i], origin.States[i]?.SortIndex ?? 0)).ToArray();
        try
        {
            if (!store.TryDropActiveIntoSettled(states, source.ThreadId, origin.SavedOrder, placement.Order, now)) return false;
        }
        catch (DbException)
        {
            return false;
        }
        var prior = origin.States[0] ?? new ThreadUiState(false, false, false, null, true, null, null, null);
        _threadUiStates[source.ThreadId] = prior with { IsSettled = true, SettledAt = now };
        _manualSettledOrder[source.ProjectId] = next;
        var replacement = source with { IsSettled = true };
        for (var i = 0; i < Threads.Count; i++)
            if (ReferenceEquals(Threads[i], source)) { Threads[i] = replacement; break; }
        if (ActiveThread?.ThreadId == source.ThreadId) ActiveThread = replacement;
        UpdateThreadRows();
        return true;
    }
}
