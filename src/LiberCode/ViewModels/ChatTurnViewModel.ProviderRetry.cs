using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    public bool ShowProviderRetry => Record.Execution?.ProviderRetry is { Attempt: > 0 } && !(!IsLive && IsUsageLimitFailure);
    public bool ProviderRetryFailed => !IsLive && Record.Execution?.Status == ThreadStatus.Failed;
    public string ProviderRetryLabel => Record.Execution?.ProviderRetry is { } retry
        ? TimelineWorkText.Format(IsLive ? "正在重试提供方（{0}）" :
            ProviderRetryFailed ? "重试 {0} 次后提供方出错" :
            Record.Execution.Status == ThreadStatus.Completed ? "提供方已恢复（{0} 次重试）" :
            "已停止重试提供方（{0}）", retry.MaxAttempts is { } max
                ? FormattableString.Invariant($"{retry.Attempt}/{max}") : retry.Attempt.ToString(CultureInfo.InvariantCulture))
        : "";
    public string ProviderRetryDetail => Record.Execution?.ProviderRetry?.Detail ?? "";
    public bool HasProviderRetryDetail => !string.IsNullOrEmpty(ProviderRetryDetail);
    private string ProviderRetryTimeSource => Record.Execution?.ProviderRetry?.StartedAt.ToString("O", CultureInfo.InvariantCulture) ?? "";
    public string ProviderRetryTimestamp => TimelineWorkText.Timestamp(ProviderRetryTimeSource);
    public string ProviderRetryTimestampTooltip => TimelineWorkText.TimestampTooltip(ProviderRetryTimeSource);
}
