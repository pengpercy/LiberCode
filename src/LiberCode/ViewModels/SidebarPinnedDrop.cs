using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record PinDragOrigin(ThreadRow Source, long Visit, string? Owner,
        ThreadRecord[] Before, int[] Slots, ThreadUiState?[] States);
    internal sealed record PinDragPlacement(PinDragOrigin Origin, ThreadRow Target, bool After,
        ThreadRecord[] Order, SidebarPinDropState[] Writes);

    internal PinDragOrigin? CapturePinDrag(ThreadRow source)
    {
        if (PersistentEngine is null || IsStaticPreview || !source.Thread.IsPinned ||
            !VisibleRecentThreads.Any(row => ReferenceEquals(row, source)) || !CanPlacePinDragRow(source)) return null;
        var before = Threads.ToArray();
        var slots = Enumerable.Range(0, before.Length).Where(index => before[index].ProjectId == source.Thread.ProjectId &&
            VisibleRecentThreads.Any(row => ReferenceEquals(row.Thread, before[index]) && CanPlacePinDragRow(row))).ToArray();
        if (slots.Length < 2 || slots.Length > 512) return null;
        return new(source, ComposerDraftVisit, ComposerContextId, before, slots,
            slots.Select(index => _threadUiStates.GetValueOrDefault(before[index].ThreadId)).ToArray());
    }

    private bool CanPlacePinDragRow(ThreadRow row) =>
        !IsOrchestrationClosing && !IsSearchingThreads && !HasSidebarTagScope && !IsBatchSelection &&
        row.Project is { IsRemote: false, IsArchived: false } && row.Thread.ImportedConversation is null &&
        row.Thread.LocalSideChatParentId is null && IsAvailableLocalThread(row.Thread) &&
        row.Thread.Status is (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
            ThreadStatus.Failed or ThreadStatus.Cancelled) &&
        !row.Thread.IsSettled && !row.IsRunning && !row.HasPendingTitleInput && !IsSnoozed(row.Thread);

    internal PinDragPlacement? PlanPinToActive(PinDragOrigin origin, ThreadRow target, bool after)
    {
        if (target.Thread.IsPinned || target.Thread.ProjectId != origin.Source.Thread.ProjectId ||
            !PinDragStillCurrent(origin, target)) return null;
        var lane = origin.Slots.Select(index => origin.Before[index]).ToList();
        if (!lane.Remove(origin.Source.Thread)) return null;
        var at = lane.IndexOf(target.Thread);
        if (at < 0) return null;
        lane.Insert(at + (after ? 1 : 0), origin.Source.Thread with { IsPinned = false });
        var order = (ThreadRecord[])origin.Before.Clone();
        var positions = GetThreadOrderSlots(origin.Before);
        var assigned = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < origin.Slots.Length; i++)
        {
            var slot = origin.Slots[i];
            order[slot] = lane[i];
            assigned[lane[i].ThreadId] = positions[slot];
        }
        // Refuse when local rank spacing cannot represent this permutation
        // without re-ranking another project's rows on the next startup.
        var effective = origin.Before.OrderBy(thread => assigned.TryGetValue(thread.ThreadId, out var rank)
                ? rank : _threadUiStates.GetValueOrDefault(thread.ThreadId)?.SortIndex ?? int.MaxValue)
            .Select(thread => thread.ThreadId);
        if (!effective.SequenceEqual(order.Select(thread => thread.ThreadId))) return null;
        var writes = origin.Slots.Select((index, i) => new SidebarPinDropState(origin.Before[index], origin.States[i],
            assigned[origin.Before[index].ThreadId])).ToArray();
        return new(origin, target, after, order, writes);
    }

    internal bool CommitPinToActive(PinDragPlacement placement)
    {
        var origin = placement.Origin;
        if (PersistentEngine is not { } store || !PinDragStillCurrent(origin, placement.Target)) return false;
        var id = origin.Source.Thread.ThreadId;
        try
        {
            if (!store.TryDropPinnedSidebarThread(placement.Writes, id)) return false;
        }
        catch (DbException error)
        {
            AppDiagnostics.Event("sidebar.pin_drop_failed", error);
            return false;
        }
        foreach (var row in placement.Writes)
        {
            var unpin = row.Thread.ThreadId == id;
            if (!unpin && row.NextRank == row.State?.SortIndex) continue;
            var prior = row.State ?? new ThreadUiState(row.Thread.IsPinned, false, false, null, true, null, null, null);
            _threadUiStates[row.Thread.ThreadId] = prior with { SortIndex = row.NextRank, IsPinned = prior.IsPinned && !unpin };
        }
        for (var index = 0; index < placement.Order.Length; index++)
            if (!ReferenceEquals(Threads[index], placement.Order[index])) Threads[index] = placement.Order[index];
        if (ActiveThread?.ThreadId == id) ActiveThread = placement.Order.Single(row => row.ThreadId == id);
        UpdateThreadRows();
        return true;
    }

    private bool PinDragStillCurrent(PinDragOrigin origin, ThreadRow target) =>
        origin.Visit == ComposerDraftVisit && origin.Owner == ComposerContextId &&
        VisibleRecentThreads.Any(row => ReferenceEquals(row, origin.Source)) &&
        VisibleRecentThreads.Any(row => ReferenceEquals(row, target)) &&
        CanPlacePinDragRow(origin.Source) && CanPlacePinDragRow(target) &&
        Threads.Count == origin.Before.Length && Threads.Select((thread, i) => ReferenceEquals(thread, origin.Before[i])).All(x => x) &&
        origin.Slots.Select((index, i) => _threadUiStates.GetValueOrDefault(origin.Before[index].ThreadId) == origin.States[i]).All(x => x);
}
