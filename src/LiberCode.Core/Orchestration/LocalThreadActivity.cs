using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public enum LocalThreadActivityPhase { Inactive, Queued, Starting, Running, WaitingForInput, WaitingForApproval }

/// <summary>Presentation only; callers supply evidence from already-owned local requests/runs.</summary>
public static class LocalThreadActivity
{
    public static LocalThreadActivityPhase Resolve(ThreadStatus status, bool hasInput, bool hasApproval,
        bool hasActiveChild, bool childRequiresApproval)
    {
        if (hasInput) return LocalThreadActivityPhase.WaitingForInput;
        if (hasApproval || childRequiresApproval) return LocalThreadActivityPhase.WaitingForApproval;
        return status switch
        {
            ThreadStatus.Preparing or ThreadStatus.Starting => LocalThreadActivityPhase.Starting,
            ThreadStatus.Queued => LocalThreadActivityPhase.Queued,
            ThreadStatus.Running or ThreadStatus.Waiting => LocalThreadActivityPhase.Running,
            ThreadStatus.Completed when hasActiveChild => LocalThreadActivityPhase.Running,
            _ => LocalThreadActivityPhase.Inactive
        };
    }

}
