using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Projects provider and local completion states without inserting status text into the assistant transcript.</summary>
public static class ProviderTurnPresentation
{
    public static string? Label(TurnExecutionInfo execution) => execution is
        { Status: ThreadStatus.Failed, Started: true, ProviderCompletedAt: null, ProviderStreamEndedEarly: true }
            ? "提供方未返回完成状态。"
            : Label(execution.Status, execution.Started, execution.ProviderCompletedAt is not null);

    public static string? Label(ThreadStatus status, bool providerStarted, bool providerCompleted = false,
        bool isSettling = false) => status switch
    {
        ThreadStatus.Interrupted => "本轮已停止。",
        ThreadStatus.Cancelled => "本轮已取消。",
        ThreadStatus.Failed when providerCompleted => "本地收尾失败。",
        ThreadStatus.Failed when providerStarted => "提供方执行失败。",
        ThreadStatus.Failed => "未能准备本轮。",
        ThreadStatus.Running or ThreadStatus.Completed when isSettling && providerCompleted =>
            "提供方已完成，正在收尾。",
        _ => null
    };

    public static TurnNotice? FinalNotice(ThreadStatus status, bool providerStarted, bool providerCompleted = false) =>
        status switch
        {
            ThreadStatus.Interrupted or ThreadStatus.Cancelled =>
                new(TurnNoticeKind.Interrupted, Label(status, providerStarted, providerCompleted)),
            ThreadStatus.Failed => new(TurnNoticeKind.Failed, Label(status, providerStarted, providerCompleted)),
            _ => null
        };
}
