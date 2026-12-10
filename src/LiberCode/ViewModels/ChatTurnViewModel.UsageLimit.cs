using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private bool IsUsageLimitFailure => Record.Execution is { Status: ThreadStatus.Failed, UsageLimit: not null };

    public bool ShowUsageLimitWarning => !IsLive && IsUsageLimitFailure;

    // Unlike scheduled work and child-agent wakes, a limit continuation follows the ordinary right-hand prompt path.
    public bool IsUsageLimitRecoveryPrompt => Record.Execution is { IsAgentWake: false, UsageLimitRecoveryOf.Length: > 0 };

    public string UsageLimitWarningLabel => Record.Execution?.UsageLimit?.ResetAt is { } resetAt
        ? TimelineWorkText.Format("已达到用量限制。请在 {0} 后重试。",
            FormatUsageLimitReset(resetAt, DateTimeOffset.UtcNow, TimeZoneInfo.Local))
        : UiText.T("已达到用量限制。");

    private string UsageLimitWarningTimeSource => (Record.Execution?.UsageLimit?.ObservedAt ?? Record.Execution?.UsageLimitAnchor?.FailedAt ??
        Record.Execution?.LocalSettlementStartedAt)?.ToString("O", CultureInfo.InvariantCulture) ?? AssistantTimestampSource;

    public string UsageLimitWarningTimestamp => TimelineWorkText.Timestamp(UsageLimitWarningTimeSource);
    public string UsageLimitWarningTimestampTooltip => TimelineWorkText.TimestampTooltip(UsageLimitWarningTimeSource);

    internal static string FormatUsageLimitReset(DateTimeOffset reset, DateTimeOffset now, TimeZoneInfo zone)
    {
        var localReset = TimeZoneInfo.ConvertTime(reset, zone);
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        var time = localReset.ToString("h:mm tt", CultureInfo.InvariantCulture);
        var daysAhead = (localReset.Date - localNow.Date).Days;
        var label = daysAhead switch
        {
            -1 => TimelineWorkText.Format("昨天 {0}", time),
            0 => time,
            1 => TimelineWorkText.Format("明天 {0}", time),
            _ => localReset.ToString(localReset.Year == localNow.Year ? "MM-dd" : "yyyy-MM-dd",
                CultureInfo.InvariantCulture) + " " + time
        };
        // Unix provides IANA IDs already. Convert when possible on Windows for consistent display.
        var zoneName = TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        return $"{label} ({zoneName})";
    }

    private void NotifyUsageLimitPresentation()
    {
        OnPropertyChanged(nameof(ShowUsageLimitWarning));
        OnPropertyChanged(nameof(UsageLimitWarningLabel));
        OnPropertyChanged(nameof(UsageLimitWarningTimestamp));
        OnPropertyChanged(nameof(UsageLimitWarningTimestampTooltip));
        OnPropertyChanged(nameof(IsUsageLimitRecoveryPrompt));
    }
}
