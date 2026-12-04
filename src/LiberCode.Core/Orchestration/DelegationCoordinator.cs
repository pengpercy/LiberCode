using System.Text.Json.Serialization;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;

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
    InteractionMode? InteractionCeiling = null)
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
        IReadOnlyList<DelegatedTaskRecord>? previewHistory = null)
    {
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
                Summary = "The host exited before this agent finished.", PendingApprovalId = null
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
                // Git uses the parent's checkout HEAD, including unpublished commits, as the new worktree base.
                var checkout = await _worktrees.CreateWorktreeAsync(execution.Directory, $"delegate-{id[5..17]}", "HEAD", ct: source.Token);
                if (!checkout.Success) throw new InvalidOperationException(checkout.ErrorMessage ?? "Unable to create the child worktree.");
                execution = execution with { Directory = checkout.WorktreePath };
                Update(id, task => task with { WorktreePath = checkout.WorktreePath, WorkingDirectory = checkout.WorktreePath }, allowTerminal: true);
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

    public DelegatedTaskRecord Cancel(string id, string? reason = null, bool suppressWake = false)
    {
        var task = GetTask(id) ?? throw new KeyNotFoundException("Delegated task not found.");
        if (task.IsNative) throw new InvalidOperationException("Stop the provider run that owns this native agent.");
        if (!task.IsActive) return task;
        if (task.ChildThreadId is { } childId) CancelChildren(childId);
        var result = Finish(id, DelegatedTaskState.Cancelled, reason ?? "Cancelled by the parent", suppressWake);
        lock (_gate)
            if (_running.TryGetValue(id, out var source)) source.Cancel();
        return result;
    }

    public void CancelChildren(string parentId)
    {
        foreach (var child in ListByParent(parentId))
        {
            if (child.IsNative) continue;
            if (child.IsActive) Cancel(child.TaskId, suppressWake: true);
            else if (child.WakeParent && !child.WakeDelivered) MarkWakeDelivered(child.TaskId);
        }
    }

    public void ApplyNative(string parentId, string scope, string nativeId, string? title, ModelSelection selection,
        DelegatedTaskState state, string? summary, bool isStart = false, string? identityScope = null)
    {
        var id = $"native:{parentId}:{identityScope ?? scope}:{nativeId}";
        DelegatedTaskRecord record;
        bool newlySettled;
        lock (_gate)
        {
            var previous = _tasks.GetValueOrDefault(id);
            // Reused native agents can start again, while late progress from a terminal run is ignored.
            if (previous is { IsActive: false } && !isStart && previous.NativeScope == scope)
            {
                if (!IsTerminal(state)) return;
                if (state == previous.State && (summary is null || summary == previous.Summary)) return;
            }
            record = previous ?? new(id, parentId, null, title ?? selection.ModelId, selection, DelegationIsolation.Shared,
                null, state, summary, DateTimeOffset.UtcNow, null, IsNative: true, NativeScope: scope);
            record = record with { State = state, Title = title ?? record.Title, Selection = selection,
                Summary = summary ?? (isStart && !record.IsActive ? null : record.Summary),
                NativeScope = scope, CompletedAt = IsTerminal(state) ? DateTimeOffset.UtcNow : null,
                StartedAt = record.StartedAt ?? (state == DelegatedTaskState.Running ? DateTimeOffset.UtcNow : null) };
            if (record == previous) return;
            Save(record, writeChildStatus: previous?.State != record.State);
            newlySettled = IsTerminal(state) && previous?.IsActive != false;
        }
        Publish(record, newlySettled);
    }

    public void InterruptNative(string parentId, string scope)
    {
        foreach (var native in ListByParent(parentId).Where(task => task.IsNative && task.NativeScope == scope && task.IsActive))
            Finish(native.TaskId, DelegatedTaskState.Interrupted, native.Summary);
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
