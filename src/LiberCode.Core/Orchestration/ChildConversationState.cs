using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Identity and read-only presentation rules shared by native and delegated child rows.</summary>
public static class ChildConversationState
{
    internal static string NativeAttemptId(string parentId, string turnId, string nativeId, ModelSelection selection)
    {
        // Native IDs may be reused in a persistent provider process; only the
        // owning application turn makes one occurrence a distinct attempt.
        // The provider may reveal its session identifier after its first child event,
        // so mutable session metadata is deliberately not part of the attempt key.
        var pieces = new[] { parentId, turnId, selection.Driver.ToString(), selection.InstanceId, nativeId };
        var identity = string.Concat(pieces.Select(value => FormattableString.Invariant($"{value.Length}:{value}")));
        return "native-attempt:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    internal static DelegatedTaskRecord? TransitionNative(DelegatedTaskRecord previous,
        ModelSelection selection, DelegatedTaskState state, string? title, string? summary, DateTimeOffset now)
    {
        if (!previous.IsActive)
        {
            // A second terminal event may fill a missing summary, but cannot
            // change the terminal state, time or text already shown.
            return state == previous.State && string.IsNullOrWhiteSpace(previous.Summary) && !string.IsNullOrWhiteSpace(summary)
                ? previous with { Summary = summary } : null;
        }
        if (state == DelegatedTaskState.Starting && previous.State != DelegatedTaskState.Starting) return null;
        return previous with
        {
            Selection = selection.Driver == ProviderDriverKind.Codex && string.IsNullOrEmpty(selection.Effort)
                ? selection with { Effort = previous.Selection.Effort } : selection,
            State = state,
            Title = title ?? previous.Title,
            Summary = string.IsNullOrWhiteSpace(summary) ? previous.Summary : summary,
            StartedAt = previous.StartedAt ?? (state == DelegatedTaskState.Running ? now : null),
            CompletedAt = IsTerminal(state) ? now : null
        };
    }

    internal static bool IsTerminal(DelegatedTaskState state) => state is DelegatedTaskState.Completed or
        DelegatedTaskState.Failed or DelegatedTaskState.Cancelled or DelegatedTaskState.Interrupted;

    /// <summary>Displays active native children only for the exact current app-owned provider turn.</summary>
    public static bool CanProjectNativeActivity(DelegatedTaskRecord task, string parentId, string? liveTurnId,
        ModelSelection? liveSelection) =>
        task.IsNative && task.IsActive && task.ParentThreadId == parentId &&
        liveTurnId is { Length: > 0 } && task.ParentRunId == liveTurnId && task.NativeScope == liveTurnId &&
        liveSelection is not null && task.Selection.InstanceId == liveSelection.InstanceId &&
        task.Selection.Driver == liveSelection.Driver;

    public static bool CanProjectApproval(DelegatedTaskRecord task, string childThreadId, string? approvalId,
        bool ownsActiveChildRun) =>
        ownsActiveChildRun && !task.IsNative && task.State == DelegatedTaskState.Waiting &&
        task.ChildThreadId == childThreadId && !string.IsNullOrEmpty(approvalId) &&
        string.Equals(task.PendingApprovalId, approvalId, StringComparison.Ordinal);

    public static bool CanProjectTerminal(DelegatedTaskRecord task, string childThreadId, DateTimeOffset? latestChildActivity,
        bool ownsActiveChildRun) =>
        !ownsActiveChildRun && !task.IsNative && !task.IsActive && task.ChildThreadId == childThreadId &&
        task.CompletedAt is { } completed && (latestChildActivity is null || latestChildActivity <= completed);

    public static TimeSpan? Elapsed(DelegatedTaskRecord task, DateTimeOffset now)
    {
        if (task.StartedAt is not { } start) return null;
        var end = task.IsActive ? now : task.CompletedAt;
        return end is not null ? end.Value >= start ? end.Value - start : TimeSpan.Zero : null;
    }
}
