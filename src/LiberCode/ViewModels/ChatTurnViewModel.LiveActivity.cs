using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private enum LiveActivityState
    {
        NotConfigured,
        Preparing,
        Starting,
        Working,
        Stopped
    }

    private LiveActivityState _liveActivityState;
    private string _liveProviderName = "";
    private string _liveActivityKey = "";
    private string? _livePauseKey;

    private bool ProviderTurnEnded => Record.Execution?.ProviderCompletedAt is not null;

    // Same live model/display receipt only; never reconstructed from stored titles.
    private HashSet<string>? _commandlessStarts;
    internal void RegisterLiveCommandlessStart(string id) =>
        (_commandlessStarts ??= new(StringComparer.Ordinal)).Add(id);

    internal bool HasLiveCommandlessStart(TurnActivityItem item) =>
        IsLive && item is { Kind: ActivityKind.Command, Lifecycle: TurnActivityLifecycle.Running, Title: "shell" } &&
        _commandlessStarts?.Contains(item.Id) == true;

    internal bool RetireLiveCommandlessStart(string id)
    {
        if (_commandlessStarts is not { } starts || !starts.Remove(id)) return false;
        foreach (var row in VisibleActivities)
            if (row.Item.Id == id) row.SetOwnedCommandlessStart(false);
        if (starts.Count == 0) _commandlessStarts = null;
        return true;
    }

    private Dictionary<string, bool>? _compactionIds;
    private bool _compactionOwnsSlot;

    internal void RegisterLiveCompaction(string id, bool explicitCompact) =>
        (_compactionIds ??= new(StringComparer.Ordinal)).TryAdd(id, explicitCompact);

    internal bool HasRunningExplicitCodexCompaction =>
        IsLive && HasLiveActivity && !ProviderTurnEnded && _compactionIds is { } compactions &&
        VisibleActivities.Any(activity => activity.Item.Lifecycle == TurnActivityLifecycle.Running &&
            compactions.GetValueOrDefault(activity.Item.Id));

    // The compacted divider survives only in the same settled live model.
    // Do not reconstruct a compaction from stored tool text or a title.
    public TurnActivityViewModel? CollapsedLatestCompaction
    {
        get
        {
            if (IsLive || Record.Execution?.Status != ThreadStatus.Completed ||
                IsUsageLimitFailure || HasInterruptedWorkFold || _hasFailedCommandTail ||
                !ShowWorkHeader || ShowWorkDetails || _compactionIds is not { Count: > 0 } admitted)
                return null;
            // Do not fall back to an older successful row if the newest admitted
            // compaction has not completed, failed, or is ambiguous.
            var latest = _workRows.OfType<TurnActivityViewModel>().LastOrDefault(row =>
                admitted.ContainsKey(row.Item.Id));
            return latest is { Item.Kind: ActivityKind.Tool, Item.Lifecycle: TurnActivityLifecycle.Completed } &&
                VisibleActivities.Count(row => row.Item.Id == latest.Item.Id) == 1 ? latest : null;
        }
    }

    public bool HasCollapsedLatestCompaction => CollapsedLatestCompaction is not null;

    private void NotifyCollapsedLatestCompaction()
    {
        OnPropertyChanged(nameof(CollapsedLatestCompaction));
        OnPropertyChanged(nameof(HasCollapsedLatestCompaction));
    }

    private bool HasOtherRunningTool => VisibleActivities.Any(activity =>
        activity.Item.Lifecycle == TurnActivityLifecycle.Running && !activity.IsReasoning && !activity.IsProviderPlan &&
        _compactionIds?.ContainsKey(activity.Item.Id) != true);

    internal void ResumeAfterCompactionEvent() =>
        ObserveLiveProviderOutput(HasOtherRunningTool ? "正在执行工具…" : "正在思考…");

    private void RefreshCompactionLabels()
    {
        if (_compactionIds is null) return;
        var current = IsLive && !ProviderTurnEnded && _livePauseKey is null && _liveActivityState == LiveActivityState.Working
            ? VisibleActivities.LastOrDefault(activity => activity.Item.Lifecycle == TurnActivityLifecycle.Running &&
                _compactionIds.ContainsKey(activity.Item.Id)) : null;
        foreach (var activity in VisibleActivities)
        {
            if (!_compactionIds.ContainsKey(activity.Item.Id)) continue;
            activity.SetCompactionLabel(activity.Item.Lifecycle switch
            {
                TurnActivityLifecycle.Completed => "上下文已压缩",
                TurnActivityLifecycle.Failed => "上下文压缩失败",
                _ => ReferenceEquals(activity, current) ? "正在压缩上下文" : "压缩上下文"
            });
        }
        var ownsSlot = current is not null && !HasOtherRunningTool;
        if (_compactionOwnsSlot == ownsSlot) return;
        _compactionOwnsSlot = ownsSlot;
        OnPropertyChanged(nameof(LiveActivityLabel));
    }

    private string EffectiveLiveActivityKey => _compactionOwnsSlot ? "正在压缩上下文"
        : _liveActivityKey == "正在思考…" &&
        !string.IsNullOrWhiteSpace(StreamingText) ? "正在回复…" : _liveActivityKey;

    public bool HasLiveActivity => _liveActivityState is LiveActivityState.Preparing or LiveActivityState.Starting or LiveActivityState.Working;

    public bool LiveActivityShowsProvider =>
        !ProviderTurnEnded && _liveActivityState == LiveActivityState.Starting && _livePauseKey is null;

    public string LiveActivityLabel => !HasLiveActivity
        ? ""
        : ProviderTurnEnded
            ? UiText.T("提供方已完成，正在收尾。")
            : _livePauseKey is { } pauseKey
            ? UiText.T(pauseKey)
            : _liveActivityState is LiveActivityState.Preparing or LiveActivityState.Starting
                ? TimelineWorkText.Format(_liveActivityKey, _liveProviderName)
                : UiText.T(EffectiveLiveActivityKey);

    internal void ConfigureLiveActivity(string providerDisplayName)
    {
        if (_liveActivityState != LiveActivityState.NotConfigured) return;
        _liveProviderName = providerDisplayName;
        // Submission starts the timer, not necessarily a provider process.
        _liveActivityKey = "正在准备 {0}…";
        _liveActivityState = LiveActivityState.Preparing;
        RefreshLiveActivityLabels();
    }

    internal void ApplyLiveStartupPhase(string phase)
    {
        if (_liveActivityState is not (LiveActivityState.Preparing or LiveActivityState.Starting)) return;
        if (phase == "ready")
        {
            ObserveLiveProviderOutput();
            return;
        }
        var key = phase switch
        {
            "starting" => "正在启动 {0}…",
            "connecting" => "正在连接 {0}…",
            "resume" => "正在恢复 {0} 会话…",
            "recover-context" => "正在将上下文交接到新的 {0} 会话…",
            "plugins" => "正在加载 {0} 插件…",
            "mcp" => "正在启动 {0} MCP 服务器…",
            "hooks" => "正在加载 {0} 钩子…",
            "skills" => "正在加载 {0} 规则和技能…",
            _ => null
        };
        // Unknown notifications must not replace the most recent observed phase.
        if (key is null || _liveActivityKey == key) return;
        _liveActivityKey = key;
        if (_liveActivityState == LiveActivityState.Preparing)
        {
            _liveActivityState = LiveActivityState.Starting;
            RefreshLiveActivityLabels();
        }
        else OnPropertyChanged(nameof(LiveActivityLabel));
    }

    internal void ObserveLiveProviderOutput(string activityKey = "正在思考…")
    {
        if (ProviderTurnEnded || !HasLiveActivity || _liveActivityState == LiveActivityState.Working && _liveActivityKey == activityKey)
            return;
        _liveActivityState = LiveActivityState.Working;
        _liveActivityKey = activityKey;
        RefreshLiveActivityLabels();
    }

    internal void SetLivePauseLabel(string? key)
    {
        if (!HasLiveActivity || _livePauseKey == key) return;
        _livePauseKey = key;
        RefreshLiveWorkTail();
        OnPropertyChanged(nameof(LiveActivityLabel));
        OnPropertyChanged(nameof(LiveActivityShowsProvider));
    }

    internal void StopLiveActivity()
    {
        if (_liveActivityState == LiveActivityState.Stopped) return;
        _liveActivityState = LiveActivityState.Stopped;
        _livePauseKey = null;
        RefreshLiveActivityLabels();
    }

    internal void RefreshLiveActivityLabels()
    {
        RefreshLiveWorkTail();
        OnPropertyChanged(nameof(HasLiveActivity));
        OnPropertyChanged(nameof(LiveActivityLabel));
        OnPropertyChanged(nameof(LiveActivityShowsProvider));
    }
}
