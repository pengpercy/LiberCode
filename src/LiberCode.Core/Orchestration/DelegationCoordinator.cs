using System.Text.Json.Serialization;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Orchestration;

public enum DelegationIsolation { Shared, Worktree }
public enum DelegatedTaskState { Starting, Running, Waiting, Completed, Failed, Cancelled, Interrupted }

public sealed record DelegatedTaskRecord(
    string TaskId,
    string ParentThreadId,
    string? ChildThreadId,
    string Title,
    ModelSelection Selection,
    DelegationIsolation Isolation,
    string? WorktreePath,
    DelegatedTaskState State,
    string? Summary,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    string? ParentRunId = null,
    string? ClientRequestId = null,
    bool WakeParent = false,
    bool WakeDelivered = false,
    bool IsNative = false,
    string? NativeScope = null,
    string? PendingApprovalId = null,
    string? WorkingDirectory = null,
    DateTimeOffset? StartedAt = null,
    RuntimeMode? RuntimeCeiling = null,
    InteractionMode? InteractionCeiling = null,
    bool InterruptedByHostExit = false,
    string? RestartNoticeNativeScope = null,
    string? RestartNoticeNativeSession = null)
{
    public bool IsActive => State is DelegatedTaskState.Starting or DelegatedTaskState.Running or DelegatedTaskState.Waiting;
}

public sealed record DelegationRequest(ThreadRecord Parent, string ParentRunId, string Directory, ModelSelection Selection,
    string Task, string Title, DelegationIsolation Isolation, RuntimeMode RuntimeMode, InteractionMode InteractionMode,
    string? ClientRequestId = null, bool WakeParent = true);

public sealed record DelegationExecution(DelegatedTaskRecord Task, ThreadRecord Thread, string Prompt, string Directory);
public sealed record DelegationResult(DelegatedTaskState State, string? Summary);

[JsonSerializable(typeof(DelegatedTaskRecord))]
internal sealed partial class DelegationJsonContext : JsonSerializerContext;

public sealed class DelegationCoordinator : IDisposable
{
    private readonly IOrchestrationEngine _engine;
    private readonly SqliteOrchestrationEngine? _store;
    private readonly WorktreeManager _worktrees = new();
    private readonly ManagedProjectWorktrees? _managedWorktrees;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DelegatedTaskRecord> _tasks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
    private readonly Func<DelegationExecution, CancellationToken, Task<DelegationResult>> _run;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    public event Action<DelegatedTaskRecord>? TaskChanged;
    public event Action<DelegatedTaskRecord>? TaskSettled;

    public DelegationCoordinator(IOrchestrationEngine engine,
        Func<DelegationExecution, CancellationToken, Task<DelegationResult>> run,
        IReadOnlyList<DelegatedTaskRecord>? previewHistory = null, ManagedProjectWorktrees? managedWorktrees = null)
    {
        _managedWorktrees = managedWorktrees;
        _engine = engine;
        _store = engine as SqliteOrchestrationEngine;
        _run = run;
        if (_store is null && previewHistory is not null)
            foreach (var task in previewHistory.Where(task => !task.IsActive))
                _tasks[task.TaskId] = task;
        foreach (var record in _store?.ReadDelegatedTasks() ?? [])
        {
            // Provider processes belong to their host run. A restart recovers their history and never replays unfinished edits.
            var task = record.IsActive ? record with
            {
                State = DelegatedTaskState.Interrupted, CompletedAt = DateTimeOffset.UtcNow,
                Summary = "The host exited before this agent finished.", PendingApprovalId = null, InterruptedByHostExit = true
            } : record;
            _tasks[task.TaskId] = task;
            if (task != record) _store!.WriteDelegatedTask(task);
        }
    }

    public DelegatedTaskRecord Start(DelegationRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Task);
        if (request.RuntimeMode > request.Parent.RuntimeMode || request.InteractionMode == InteractionMode.Default && request.Parent.InteractionMode == InteractionMode.Plan)
            throw new InvalidOperationException("A child cannot run with broader permissions or interaction mode than its parent.");
        if (!Path.IsPathFullyQualified(request.Directory) || !Directory.Exists(request.Directory))
            throw new InvalidOperationException("The parent working directory is unavailable.");

        DelegationExecution execution;
        CancellationTokenSource source;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_engine.GetThread(request.Parent.ThreadId) is null)
                throw new InvalidOperationException("The parent thread no longer exists.");
            if (request.ClientRequestId is { Length: > 0 } receipt &&
                _tasks.Values.FirstOrDefault(task => task.ParentThreadId == request.Parent.ThreadId &&
                    task.ParentRunId == request.ParentRunId && task.ClientRequestId == receipt) is { } existing)
                return existing;
            if (_tasks.Values.Any(task => !task.IsNative && task.ChildThreadId == request.Parent.ThreadId &&
                task.State == DelegatedTaskState.Cancelled && _running.ContainsKey(task.TaskId)))
                throw new InvalidOperationException("This delegated run is stopping and cannot start another child.");

            var child = _store is not null
                ? request.Parent with { ThreadId = $"thread:{Guid.NewGuid():N}", Title = request.Title, Turns = [],
                    IsPinned = false, IsSettled = false, ParticipatingDrivers = [request.Selection.Driver] }
                : _engine.CreateThread(request.Parent.ProjectId, request.Parent.ProjectName, request.Title, request.Selection, request.RuntimeMode);
            child = child with { Selection = request.Selection, RuntimeMode = request.RuntimeMode, InteractionMode = request.InteractionMode,
                Status = ThreadStatus.Preparing, UpdatedRelative = "刚刚" };
            var record = new DelegatedTaskRecord($"task:{Guid.NewGuid():N}", request.Parent.ThreadId, child.ThreadId,
                request.Title, request.Selection, request.Isolation, null, DelegatedTaskState.Starting, null, DateTimeOffset.UtcNow, null,
                request.ParentRunId, request.ClientRequestId, request.WakeParent, WorkingDirectory: request.Directory,
                RuntimeCeiling: request.RuntimeMode, InteractionCeiling: request.InteractionMode);
            _store?.CreateDelegatedChild(child, record);
            _tasks.Add(record.TaskId, record);
            source = new CancellationTokenSource();
            _running.Add(record.TaskId, source);
            execution = new(record, child, request.Task, request.Directory);
        }
        Publish(execution.Task);
        _ = ExecuteAsync(execution, source);
        return execution.Task;
    }

    private async Task ExecuteAsync(DelegationExecution execution, CancellationTokenSource source)
    {
        var id = execution.Task.TaskId;
        try
        {
            if (execution.Task.Isolation == DelegationIsolation.Worktree)
            {
                var branch = $"delegate-{id[5..17]}";
                if (await TryPrepareNamedOrdinaryDelegationAsync(execution, branch, source.Token) is { } named)
                {
                    execution = execution with { Directory = named };
                }
                else
                {
                    // A standalone ordinary checkout keeps its existing exact
                    // HEAD behavior, including unpublished commits.
                    var checkout = await _worktrees.CreateWorktreeAsync(execution.Directory, branch, "HEAD", ct: source.Token);
                    if (checkout.Success)
                    {
                        execution = execution with { Directory = checkout.WorktreePath };
                        Update(id, task => task with { WorktreePath = checkout.WorktreePath, WorkingDirectory = checkout.WorktreePath }, allowTerminal: true);
                    }
                    else if (checkout.DiscoveryFailure == WorktreeDiscoveryFailure.NotARepository)
                    {
                        var path = await PrepareManagedDelegationAsync(execution, branch, source.Token);
                        execution = execution with { Directory = path };
                    }
                    else throw new InvalidOperationException(checkout.ErrorMessage ?? "Unable to create the child worktree.");
                }
            }
            source.Token.ThrowIfCancellationRequested();
            var result = await _run(execution with { Task = GetTask(id)! }, source.Token);
            Finish(id, result.State, result.Summary);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { Finish(id, DelegatedTaskState.Cancelled, "Cancelled"); }
        catch (Exception ex) { Finish(id, DelegatedTaskState.Failed, ex.Message); }
        finally
        {
            lock (_gate) _running.Remove(id);
            source.Dispose();
        }
    }

    private async Task<string?> TryPrepareNamedOrdinaryDelegationAsync(DelegationExecution execution, string branch,
        CancellationToken token)
    {
        var projectId = execution.Thread.ProjectId;
        if (_store is not { } store || _managedWorktrees is not { } manager) return null;
        var (applies, source) = store.ReadNamedLocalDelegationSource(projectId, execution.Directory, execution.Task);
        if (!applies) return null;
        if (source is null) throw new IOException("The original project no longer authorizes this named worktree delegation.");
        var guard = new GitWorkspaceService();
        var originalOwner = await guard.ReadWorktreeOwnershipAsync(source.Root, token);
        if (source.Branch is not null && (originalOwner is null || originalOwner.Reference != "refs/heads/" + source.Branch))
            throw new IOException("The original named checkout changed before its delegated worktree could be prepared.");

        var child = await manager.TryCreateNamedLocalDelegationAsync(source.Root, ProjectConfiguration.Read(source.ConfigurationJson),
            source.Branch, branch, token);
        if (child is null) return null;
        var retained = false;
        try
        {
            var primary = child.Checkouts.Single(checkout => ProjectMachine.Local.SamePath(checkout.Source, source.Root));
            if (await guard.ReadWorktreeOwnershipAsync(source.Root, token) is not { } owner || owner != originalOwner ||
                !ProjectMachine.Local.SamePath(owner.Root, source.Root) || owner.Reference != "refs/heads/" + child.BaseRef ||
                await _worktrees.ResolveWorktreeBaseCommitAsync(source.Root, "HEAD", token) != primary.BaseCommit)
                throw new IOException("The parent branch changed before the delegated worktree could be assigned.");

            DelegatedTaskRecord prepared;
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                var current = _tasks[execution.Task.TaskId];
                if (!current.IsActive || current.WorktreePath is not null)
                    throw new IOException("The delegated task is no longer waiting for its worktree.");
                prepared = current with { WorktreePath = child.ProjectPath, WorkingDirectory = child.ProjectPath };
                if (!store.TryBindNamedLocalDelegation(projectId, execution.Directory, source, child, current, prepared))
                    throw new IOException("The parent project changed before the delegated worktree could be assigned.");
                retained = true;
                ApplySavedTask(prepared);
            }
            Publish(prepared);
            return child.ProjectPath;
        }
        finally
        {
            if (!retained) await manager.DiscardUnstartedNamedDelegationAsync(child);
        }
    }

    private async Task<string> PrepareManagedDelegationAsync(DelegationExecution execution, string branch, CancellationToken token)
    {
        var projectId = execution.Thread.ProjectId;
        if (_store is not { } store || _managedWorktrees is not { } manager ||
            store.ReadManagedDelegationSource(execution.Task.ParentThreadId, projectId, execution.Directory) is not { } source)
            throw new IOException("The parent does not own a live local managed worktree in this project.");

        var child = await manager.CreateDelegationFromContainerAsync(source.Workspace, branch, token);
        var retained = false;
        try
        {
            DelegatedTaskRecord prepared;
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                var current = _tasks[execution.Task.TaskId];
                if (!current.IsActive || current.WorktreePath is not null)
                    throw new IOException("The delegated task is no longer waiting for its worktree.");
                prepared = current with { WorktreePath = child.ProjectPath, WorkingDirectory = child.ProjectPath };
                if (!store.TryBindManagedDelegation(projectId, execution.Directory, source, child, current, prepared))
                    throw new IOException("The parent workspace changed before the delegated worktree could be assigned.");
                retained = true;
                ApplySavedTask(prepared);
            }
            Publish(prepared);
            return child.ProjectPath;
        }
        finally
        {
            if (!retained) await manager.DiscardUnstartedDelegationAsync(child);
        }
    }

    public bool HasActiveWorktree(string path)
    {
        lock (_gate) return _tasks.Values.Any(task => task.IsActive && task.WorktreePath == path) ||
            (_store?.ReadDelegatedTasks().Any(task => task.IsActive && task.WorktreePath == path) ?? false);
    }

    public DelegatedTaskRecord? GetTask(string id)
    {
        lock (_gate) return _tasks.GetValueOrDefault(id);
    }

    public IReadOnlyList<DelegatedTaskRecord> ListByParent(string id)
    {
        lock (_gate) return _tasks.Values.Where(task => task.ParentThreadId == id).OrderBy(task => task.CreatedAt).ToArray();
    }

    public DelegatedTaskRecord? FindByChild(string id)
    {
        lock (_gate) return _tasks.Values.FirstOrDefault(task => task.ChildThreadId == id);
    }

    public IReadOnlyDictionary<string, string> ReadTagVisibilityParents()
    {
        lock (_gate)
        {
            var parents = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var task in _tasks.Values)
                if (!task.IsNative && task.ChildThreadId is { } id)
                    parents.TryAdd(id, task.ParentThreadId);
            return parents;
        }
    }

    internal IReadOnlySet<string> ParentsAwaitingActiveLocalResults()
    {
        lock (_gate) return _tasks.Values.Where(task => !task.IsNative && task.IsActive && task.WakeParent)
            .Select(task => task.ParentThreadId).ToHashSet(StringComparer.Ordinal);
    }

    public IReadOnlyList<string> ParentsWithPendingResults()
    {
        lock (_gate) return _tasks.Values.Where(task => !task.IsActive && task.WakeParent && !task.WakeDelivered)
            .Select(task => task.ParentThreadId).Distinct().ToArray();
    }

    public void ReportRunState(string childId, DelegatedTaskState state, string? approvalId = null)
    {
        // Progress alone cannot settle a generic child. Its runner return
        // carries the final summary (or cancellation supplies a decision).
        // A terminal notification arriving first would otherwise consume the
        // parent wake with an incomplete result and discard the real outcome.
        if (IsTerminal(state)) return;
        if (FindByChild(childId) is { IsActive: true } task)
            Update(task.TaskId, current => current with
            {
                State = state, PendingApprovalId = approvalId,
                StartedAt = current.StartedAt ?? (state == DelegatedTaskState.Running ? DateTimeOffset.UtcNow : null)
            });
    }

    public async Task<(DelegatedTaskRecord Task, bool TimedOut)> WaitAsync(string id, TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            while (true)
            {
                Task changed;
                lock (_gate)
                {
                    var task = _tasks[id];
                    if (!task.IsActive || task.PendingApprovalId is not null) return (task, false);
                    changed = _changed.Task;
                }
                await changed.WaitAsync(deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (GetTask(id)!, true); }
    }

    public async Task AwaitChildUpdateAsync(string parentId, CancellationToken ct)
    {
        Task changed;
        lock (_gate)
        {
            var children = _tasks.Values.Where(task => task.ParentThreadId == parentId && !task.IsNative).ToArray();
            if (!children.Any(task => task.IsActive) || children.Any(task => !task.IsActive && task.WakeParent && !task.WakeDelivered)) return;
            changed = _changed.Task;
        }
        await changed.WaitAsync(ct);
    }

    public void EnableWake(string id) => Update(id, task => task with { WakeParent = true }, allowTerminal: true);
    public void MarkWakeDelivered(string id) => Update(id, task => task with { WakeDelivered = true }, allowTerminal: true);

    private sealed record CancellationChange(DelegatedTaskRecord Record, bool Settled, CancellationTokenSource? Source);

    public DelegatedTaskRecord Cancel(string id, string? reason = null, bool suppressWake = false)
    {
        var changes = new List<CancellationChange>();
        try
        {
            lock (_gate)
            {
                var task = _tasks.GetValueOrDefault(id) ?? throw new KeyNotFoundException("Delegated task not found.");
                if (task.IsNative) throw new InvalidOperationException("Stop the provider run that owns this native agent.");
                if (!task.IsActive) return task;
                CancelSubtrees([task], changes, id, reason ?? "Cancelled by the parent", suppressWake);
                return _tasks[id];
            }
        }
        finally { SignalAndPublishCancellation(changes); }
    }

    public void CancelChildren(string parentId)
    {
        var changes = new List<CancellationChange>();
        try
        {
            lock (_gate)
                CancelSubtrees(_tasks.Values.Where(task => task.ParentThreadId == parentId), changes);
        }
        finally { SignalAndPublishCancellation(changes); }
    }

    // Called under _gate. Record every transition before any runner is
    // notified, so a reentrant cancellation callback cannot extend the tree
    // while an ancestor still appears active.
    private void CancelSubtrees(IEnumerable<DelegatedTaskRecord> roots, List<CancellationChange> changes,
        string? explicitRootId = null, string? reason = null, bool suppressRootWake = true)
    {
        var children = _tasks.Values.Where(task => !task.IsNative)
            .ToLookup(task => task.ParentThreadId, StringComparer.Ordinal);
        var pending = new Stack<DelegatedTaskRecord>(roots.Where(task => !task.IsNative));
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var order = new Stack<DelegatedTaskRecord>();
        while (pending.TryPop(out var task))
        {
            if (!visited.Add(task.TaskId)) continue;
            order.Push(task);
            // A fully settled conversation may have been reopened for
            // unrelated work. Only cross a terminal node still unwinding
            // its original generic runner.
            if ((task.IsActive || _running.ContainsKey(task.TaskId)) && task.ChildThreadId is { } childThread)
                foreach (var nested in children[childThread])
                    pending.Push(nested);
        }

        // Descendants' wake receipts are suppressed before the outer cancelled
        // outcome can notify its parent.
        foreach (var previous in order)
        {
            if (previous.IsActive)
            {
                var explicitRoot = previous.TaskId == explicitRootId;
                var cancelled = previous with
                {
                    State = DelegatedTaskState.Cancelled,
                    Summary = explicitRoot ? reason : "Cancelled by the parent",
                    CompletedAt = DateTimeOffset.UtcNow,
                    PendingApprovalId = null,
                    WakeParent = explicitRoot && !suppressRootWake && previous.WakeParent
                };
                Save(cancelled, writeChildStatus: true);
                changes.Add(new(cancelled, Settled: true, _running.GetValueOrDefault(previous.TaskId)));
            }
            else if (previous.WakeParent && !previous.WakeDelivered)
            {
                var acknowledged = previous with { WakeDelivered = true };
                Save(acknowledged, writeChildStatus: false);
                changes.Add(new(acknowledged, Settled: false, Source: null));
            }
        }
    }

    private void SignalAndPublishCancellation(List<CancellationChange> changes)
    {
        // Signal every affected local runner even if an individual runner
        // exits first or one of its cancellation callbacks misbehaves.
        foreach (var change in changes)
            try { change.Source?.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (AggregateException error)
            {
                System.Diagnostics.Trace.TraceWarning("A delegated cancellation callback failed: {0}", error.GetType().Name);
            }

        foreach (var change in changes)
            Publish(change.Record, change.Settled);
    }

    public void ApplyNative(string parentId, string scope, string nativeId, string? title, ModelSelection selection,
        DelegatedTaskState state, string? summary, bool isStart = false, string? identityScope = null,
        string? restartNoticeScope = null, string? restartNoticeSession = null)
    {
        if (string.IsNullOrWhiteSpace(parentId) || string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(nativeId))
            return;
        var id = ChildConversationState.NativeAttemptId(parentId, scope, nativeId, selection);
        DelegatedTaskRecord record;
        bool newlySettled;
        lock (_gate)
        {
            if (_disposed) return;
            var previous = _tasks.GetValueOrDefault(id);
            var now = DateTimeOffset.UtcNow;
            if (previous is not null)
            {
                // A start replay or late terminal update cannot reopen a settled
                // attempt. Another owning turn with the same wire ID is separate.
                var updated = ChildConversationState.TransitionNative(previous, selection, state, title, summary, now);
                if (updated is null) return;
                if (previous.RestartNoticeNativeScope is null && restartNoticeScope is not null && restartNoticeSession is not null)
                    updated = updated with { RestartNoticeNativeScope = restartNoticeScope, RestartNoticeNativeSession = restartNoticeSession };
                if (updated == previous) return;
                record = updated;
            }
            else
                record = new(id, parentId, null, title ?? selection.ModelId, selection, DelegationIsolation.Shared,
                    null, state, summary, now, IsTerminal(state) ? now : null, ParentRunId: scope,
                    IsNative: true, NativeScope: scope, StartedAt: state == DelegatedTaskState.Running ? now : null,
                    RestartNoticeNativeScope: restartNoticeScope, RestartNoticeNativeSession: restartNoticeSession);
            Save(record, writeChildStatus: false);
            newlySettled = IsTerminal(record.State) && previous?.IsActive != false;
        }
        Publish(record, newlySettled);
    }

    public void InterruptNative(string parentId, string scope)
    {
        foreach (var native in ListByParent(parentId).Where(task => task.IsNative && task.NativeScope == scope && task.IsActive))
            Update(native.TaskId, task => task.IsNative && task.ParentThreadId == parentId && task.NativeScope == scope
                ? task with { State = DelegatedTaskState.Interrupted, CompletedAt = DateTimeOffset.UtcNow,
                    PendingApprovalId = null }
                : task);
    }

    private static bool IsTerminal(DelegatedTaskState state) => state is DelegatedTaskState.Completed or DelegatedTaskState.Failed or
        DelegatedTaskState.Cancelled or DelegatedTaskState.Interrupted;

    private DelegatedTaskRecord Finish(string id, DelegatedTaskState state, string? summary, bool suppressWake = false) =>
        Update(id, task => task with { State = IsTerminal(state) ? state : DelegatedTaskState.Failed,
            Summary = summary, CompletedAt = DateTimeOffset.UtcNow, PendingApprovalId = null,
            WakeParent = task.WakeParent && !suppressWake });

    private DelegatedTaskRecord Update(string id, Func<DelegatedTaskRecord, DelegatedTaskRecord> change, bool allowTerminal = false)
    {
        DelegatedTaskRecord record;
        bool settled;
        lock (_gate)
        {
            var previous = _tasks[id];
            if (!allowTerminal && !previous.IsActive) return previous;
            record = change(previous);
            if (record == previous) return previous;
            Save(record, writeChildStatus: previous.State != record.State);
            settled = previous.IsActive && !record.IsActive;
        }
        Publish(record, settled);
        return record;
    }

    private void Save(DelegatedTaskRecord task, bool writeChildStatus)
    {
        _store?.WriteDelegatedTask(task, writeChildStatus);
        ApplySavedTask(task);
    }

    private void ApplySavedTask(DelegatedTaskRecord task)
    {
        _tasks[task.TaskId] = task;
        var previous = _changed;
        _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.TrySetResult();
    }

    private void Publish(DelegatedTaskRecord task, bool settled = false)
    {
        TaskChanged?.Invoke(task);
        if (settled) TaskSettled?.Invoke(task);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var source in _running.Values) source.Cancel();
        }
    }
}
