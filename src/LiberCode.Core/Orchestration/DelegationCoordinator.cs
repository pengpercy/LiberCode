using System.Collections.Concurrent;
using LiberCode.Contracts;
using LiberCode.Core.Git;

namespace LiberCode.Core.Orchestration;

public enum DelegationIsolation
{
    Shared,
    Worktree
}

public enum DelegatedTaskState
{
    Running,
    Completed,
    Failed,
    Cancelled
}

public sealed record DelegatedTaskRecord(
    string TaskId,
    string ParentThreadId,
    string ChildThreadId,
    string Title,
    ModelSelection Selection,
    DelegationIsolation Isolation,
    string? WorktreePath,
    DelegatedTaskState State,
    string? Summary,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);

public sealed class DelegationCoordinator
{
    private readonly IOrchestrationEngine _engine;
    private readonly WorktreeManager _worktrees;
    private readonly ConcurrentDictionary<string, DelegatedTaskRecord> _tasks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _tokens = new(StringComparer.Ordinal);

    /// <summary>
    /// Reactive wakeup fired whenever a child task completes, fails, or is cancelled.
    /// </summary>
    public event Action<DelegatedTaskRecord>? TaskSettled;

    public DelegationCoordinator(IOrchestrationEngine engine, WorktreeManager? worktrees = null)
    {
        _engine = engine;
        _worktrees = worktrees ?? new WorktreeManager();
    }

    public async Task<DelegatedTaskRecord> StartDelegationAsync(
        string parentThreadId,
        string projectId,
        string projectName,
        string title,
        string taskPrompt,
        ModelSelection selection,
        DelegationIsolation isolation = DelegationIsolation.Shared,
        string? repoRoot = null,
        CancellationToken ct = default)
    {
        string? worktreePath = null;
        if (isolation == DelegationIsolation.Worktree && !string.IsNullOrWhiteSpace(repoRoot))
        {
            var createdWt = await _worktrees.CreateWorktreeAsync(repoRoot, $"delegate-{Guid.NewGuid().ToString("N")[..6]}", ct: ct);
            if (!createdWt.Success)
                throw new InvalidOperationException($"Worktree creation failed: {createdWt.ErrorMessage}");
            worktreePath = createdWt.WorktreePath;
        }

        var childThread = _engine.CreateThread(projectId, projectName, title, selection, RuntimeMode.Auto);
        var taskId = $"task:{Guid.NewGuid():N}";
        var record = new DelegatedTaskRecord(
            TaskId: taskId,
            ParentThreadId: parentThreadId,
            ChildThreadId: childThread.ThreadId,
            Title: title,
            Selection: selection,
            Isolation: isolation,
            WorktreePath: worktreePath,
            State: DelegatedTaskState.Running,
            Summary: null,
            CreatedAt: DateTimeOffset.UtcNow,
            CompletedAt: null);

        _tasks[taskId] = record;
        _tokens[taskId] = new CancellationTokenSource();
        return record;
    }

    public DelegatedTaskRecord? GetTask(string taskId) =>
        _tasks.TryGetValue(taskId, out var task) ? task : null;

    public IReadOnlyList<DelegatedTaskRecord> ListByParent(string parentThreadId) =>
        _tasks.Values.Where(t => t.ParentThreadId == parentThreadId).OrderBy(t => t.CreatedAt).ToList();

    public DelegatedTaskRecord CompleteTask(string taskId, string summary)
    {
        if (!_tasks.TryGetValue(taskId, out var existing))
            throw new KeyNotFoundException($"Delegated task not found: {taskId}");

        var settled = existing with
        {
            State = DelegatedTaskState.Completed,
            Summary = summary,
            CompletedAt = DateTimeOffset.UtcNow
        };
        _tasks[taskId] = settled;
        CleanupToken(taskId);
        TaskSettled?.Invoke(settled);
        return settled;
    }

    public DelegatedTaskRecord CancelTask(string taskId, string? reason = null)
    {
        if (!_tasks.TryGetValue(taskId, out var existing))
            throw new KeyNotFoundException($"Delegated task not found: {taskId}");

        if (existing.State != DelegatedTaskState.Running)
            return existing;

        if (_tokens.TryRemove(taskId, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }

        var cancelled = existing with
        {
            State = DelegatedTaskState.Cancelled,
            Summary = reason ?? "Cancelled by orchestrator",
            CompletedAt = DateTimeOffset.UtcNow
        };
        _tasks[taskId] = cancelled;
        TaskSettled?.Invoke(cancelled);
        return cancelled;
    }

    private void CleanupToken(string taskId)
    {
        if (_tokens.TryRemove(taskId, out var cts))
            cts.Dispose();
    }
}
