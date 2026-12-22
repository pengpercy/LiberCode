using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record FirstSidebarPinDrag(ThreadRow Row, SqliteOrchestrationEngine Store, long Visit,
        string? Context, string Location, ThreadUiState? State);

    private bool CanDropFirstSidebarPin(ThreadRow row) =>
        IsSidebarOpen && !IsImportedPreview && !IsScheduledWorker && !IsStaticPreview && !IsSettingsOpen &&
        !IsOverlayOpen && !IsModelPickerOpen && !HasProjectFilter && !HasSidebarActiveGroupSections &&
        row.Thread is { IsPinned: false, ForkedFrom: null, IsBorrowedWorktree: false } &&
        IsSidebarRootThread(row.Thread) && !row.CheckoutMissing && row.Project.Id is not ("default-workspace" or ScratchProjectId) &&
        Projects.Count == 1 && ReferenceEquals(Projects[0], row.Project) &&
        VisibleRecentThreads.Any(visible => ReferenceEquals(row, visible)) &&
        Threads.All(thread => !thread.IsPinned) && CanPlacePinDragRow(row) &&
        _threadUiStates.GetValueOrDefault(row.Thread.ThreadId) is not { WorktreePath: not null };

    internal FirstSidebarPinDrag? CaptureFirstSidebarPin(ThreadRow row) =>
        PersistentEngine is { } store && CanDropFirstSidebarPin(row)
            ? new(row, store, ComposerDraftVisit, ComposerContextId, row.Project.Location,
                _threadUiStates.GetValueOrDefault(row.Thread.ThreadId))
            : null;

    internal bool OwnsFirstSidebarPin(FirstSidebarPinDrag origin) =>
        ReferenceEquals(PersistentEngine, origin.Store) && origin.Visit == ComposerDraftVisit &&
        origin.Context == ComposerContextId && origin.Location == origin.Row.Project.Location &&
        _threadUiStates.GetValueOrDefault(origin.Row.Thread.ThreadId) == origin.State && CanDropFirstSidebarPin(origin.Row);

    internal bool CommitFirstSidebarPin(FirstSidebarPinDrag origin)
    {
        if (!OwnsFirstSidebarPin(origin)) return false;
        var source = origin.Row.Thread;
        var index = Threads.ToList().FindIndex(thread => ReferenceEquals(thread, source));
        if (index < 0) return false;
        try
        {
            if (origin.Store.TryDropFirstSidebarPin(source, origin.State, origin.Location) is not { } next) return false;
            _threadUiStates[source.ThreadId] = next;
            PublishSidebarThread(index, source with { IsPinned = true });
            return true;
        }
        catch (DbException) { return false; }
    }
}
