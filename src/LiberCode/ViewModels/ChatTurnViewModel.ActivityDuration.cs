using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private TurnActivityClock? _activityClock;
    private bool _localSaveFailed;

    public string LiveWorkedDuration
    {
        get
        {
            var seconds = (_activityClock?.ElapsedMilliseconds ?? 0) / 1000;
            var duration = seconds switch
            {
                < 60 => TimelineWorkText.Format("{0} 秒", seconds),
                < 3600 => TimelineWorkText.Format("{0} 分 {1} 秒", seconds / 60, seconds % 60),
                _ => TimelineWorkText.Format("{0} 小时 {1} 分 {2} 秒", seconds / 3600, seconds / 60 % 60, seconds % 60)
            };
            return TimelineWorkText.Format("已工作 {0}", duration);
        }
    }

    public bool ShowTerminalStatus => !IsLive && !string.IsNullOrWhiteSpace(TerminalStatusLabel);

    public string TerminalStatusLabel
    {
        get
        {
            if (_localSaveFailed) return UiText.T("本地收尾失败。");
            if (IsUsageLimitFailure || HasTimelineNotices || Record.Execution is not { } execution) return "";
            return ProviderTurnPresentation.Label(execution.Status, execution.Started,
                execution.ProviderCompletedAt is not null) is { } key ? UiText.T(key) : "";
        }
    }

    internal void BeginActivityClock() => _activityClock ??= new TurnActivityClock();

    internal void StopActivityClock()
    {
        _activityClock?.Stop();
        NotifyLiveElapsed();
    }

    internal long? ActivityDurationMilliseconds => _activityClock?.ElapsedMilliseconds;

    internal void NotifyLiveElapsed() => OnPropertyChanged(nameof(LiveWorkedDuration));

    internal void MarkLocalSaveFailed()
    {
        _localSaveFailed = true;
        NotifyTerminalStatus();
    }

    private void NotifyTerminalStatus()
    {
        OnPropertyChanged(nameof(TerminalStatusLabel));
        OnPropertyChanged(nameof(ShowTerminalStatus));
    }
}
