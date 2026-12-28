using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Window-local route history, not sidebar order. Retain only existing local
    // ordinary thread identities, never file content, model/permission choices,
    // imported/borrowed/delegated routes or the project draft.
    private const int ThreadVisitHistoryLimit = 64;
    private sealed record ThreadVisit(string ThreadId, string ProjectId, string Location);
    private sealed record ThreadVisitMove(ThreadVisit Source, ThreadVisit Destination, int Index, long Revision);
    private readonly List<ThreadVisit> _threadVisitHistory = [];
    private int _threadVisitIndex = -1;
    private long _threadVisitRevision;
    private ThreadVisitMove? _committingThreadVisit;

    public bool CanNavigateThreadVisitBack => FindThreadVisit(-1) is not null;
    public bool CanNavigateThreadVisitForward => FindThreadVisit(1) is not null;

    private ThreadRecord? UniqueThreadVisitOwner(string threadId)
    {
        ThreadRecord? owner = null;
        foreach (var thread in Threads)
        {
            if (thread.ThreadId != threadId) continue;
            // Count every projected occurrence before testing eligibility:
            // even an imported/borrowed duplicate makes the identity ambiguous.
            if (owner is not null) return null;
            owner = thread;
        }
        return owner;
    }

    private ProjectOption? UniqueThreadVisitProject(string projectId)
    {
        ProjectOption? owner = null;
        foreach (var project in Projects)
        {
            if (project.Id != projectId) continue;
            if (owner is not null) return null;
            owner = project;
        }
        return owner;
    }

    private ThreadVisit? LocalThreadVisit(ThreadRecord? thread)
    {
        if (thread is not { ImportedConversation: null, LocalSideChatParentId: null, IsBorrowedWorktree: false } ||
            UniqueThreadVisitOwner(thread.ThreadId) is not { } owner || owner.ProjectId != thread.ProjectId)
            return null;
        return LocalThreadVisitFromUniqueOwner(owner);
    }

    private ThreadVisit? LocalThreadVisitFromUniqueOwner(ThreadRecord thread)
    {
        if (PersistentEngine is null || thread is not { ImportedConversation: null, LocalSideChatParentId: null,
                IsBorrowedWorktree: false } ||
            UniqueThreadVisitProject(thread.ProjectId) is not { IsRemote: false, IsArchived: false } project ||
            !IsAvailableLocalThread(thread)) return null;
        // Existing workspace target resolution is pure metadata; do not
        // admit a designated default directory, delegated or managed worktree.
        var target = CaptureThreadWorkspaceTarget(thread);
        return target is { Host: null, IsWorktree: false, Path: { Length: > 0 } location,
                ProjectRoot: { Length: > 0 } projectRoot } && location == projectRoot && location == project.Location
            ? new(thread.ThreadId, thread.ProjectId, location) : null;
    }

    private ThreadRecord? ResolveThreadVisit(ThreadVisit visit) =>
        UniqueThreadVisitOwner(visit.ThreadId) is { } owner && LocalThreadVisitFromUniqueOwner(owner) == visit
            ? owner : null;

    // A same-route record refresh never pushes another entry. If its
    // workspace ownership actually changed, retire the old history.
    private void ObserveThreadVisit(ThreadRecord? oldThread, ThreadRecord? newThread)
    {
        var oldVisit = LocalThreadVisit(oldThread);
        var next = LocalThreadVisit(newThread);
        if (oldThread?.ThreadId == newThread?.ThreadId)
        {
            if (_threadVisitIndex >= 0 && _threadVisitHistory[_threadVisitIndex] != next)
            {
                _threadVisitHistory.Clear();
                _threadVisitIndex = -1;
                if (next is not null)
                {
                    _threadVisitHistory.Add(next);
                    _threadVisitIndex = 0;
                }
                ++_threadVisitRevision;
            }
            return;
        }
        var move = _committingThreadVisit;
        _committingThreadVisit = null;

        if (move is not null && move.Revision == _threadVisitRevision &&
            oldVisit == move.Source && next == move.Destination &&
            move.Index >= 0 && move.Index < _threadVisitHistory.Count &&
            _threadVisitHistory[move.Index] == next)
        {
            _threadVisitIndex = move.Index;
        }
        else
        {
            // An unsupported or unowned route is a conservative boundary. Do
            // not let a subsequent click resurrect its prior local history.
            if (oldVisit is null || _threadVisitIndex < 0 ||
                _threadVisitHistory[_threadVisitIndex] != oldVisit || next is null)
            {
                _threadVisitHistory.Clear();
                _threadVisitIndex = -1;
            }
            else if (_threadVisitIndex + 1 < _threadVisitHistory.Count)
                _threadVisitHistory.RemoveRange(_threadVisitIndex + 1, _threadVisitHistory.Count - _threadVisitIndex - 1);

            if (next is not null)
            {
                _threadVisitHistory.Add(next);
                if (_threadVisitHistory.Count > ThreadVisitHistoryLimit) _threadVisitHistory.RemoveAt(0);
                _threadVisitIndex = _threadVisitHistory.Count - 1;
            }
        }
        ++_threadVisitRevision;
    }

    // A deleted/archived/changed checkout is not a visit that can be replayed.
    // Find only the exact immediate neighbor, never extrapolate from shelf
    // ordering or skip into an unrelated route when ownership is unavailable.
    private ThreadVisit? CurrentThreadVisit() =>
        !IsOrchestrationClosing && !IsViewingNativeAgent && LocalThreadVisit(ActiveThread) is { } source &&
        _threadVisitIndex >= 0 && _threadVisitIndex < _threadVisitHistory.Count &&
        _threadVisitHistory[_threadVisitIndex] == source ? source : null;

    internal bool OwnsThreadVisitHistory => CurrentThreadVisit() is not null;

    private ThreadVisitMove? FindThreadVisit(int direction)
    {
        if (direction is not (-1 or 1) || CurrentThreadVisit() is not { } source) return null;
        var index = _threadVisitIndex + direction;
        if (index < 0 || index >= _threadVisitHistory.Count) return null;
        var destination = _threadVisitHistory[index];
        return destination != source && ResolveThreadVisit(destination) is not null
            ? new(source, destination, index, _threadVisitRevision) : null;
    }

    private void NotifyThreadVisitAvailability()
    {
        OnPropertyChanged(nameof(CanNavigateThreadVisitBack));
        OnPropertyChanged(nameof(CanNavigateThreadVisitForward));
    }

    internal Task<bool> NavigateThreadVisitAsync(int direction, Func<bool> stillAvailable)
    {
        if (!stillAvailable() || FindThreadVisit(direction) is not { } move) return Task.FromResult(false);
        var visit = ComposerDraftVisit;
        return SelectWorkspaceDestinationAfterDraftAsync(
            () => LocalThreadVisit(ActiveThread) == move.Destination,
            () =>
            {
                // The shared selection gate flushes the inspector first and
                // drops superseded intents. Resolve the canonical recipient
                // again after that await; never mutate the cursor on request.
                if (!stillAvailable() || ComposerDraftVisit != visit || FindThreadVisit(direction) != move ||
                    ResolveThreadVisit(move.Destination) is not { } target) return false;
                _committingThreadVisit = move;
                try { SelectThread(target, fromSidebar: false, explicitEntry: true); }
                finally
                {
                    if (ReferenceEquals(_committingThreadVisit, move)) _committingThreadVisit = null;
                }
                if (LocalThreadVisit(ActiveThread) != move.Destination || _threadVisitIndex != move.Index ||
                    _threadVisitRevision != move.Revision + 1) return false;
                RememberLocalStartProject(CurrentProject);
                return true;
            });
    }
}
