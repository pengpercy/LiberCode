using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string UsagePage = "Usage";
    private const string UsageInterval = "本机统计时段";
    private const string UsageSevenDays = "最近 7 天";
    private const string UsageTwentyFourHours = "最近 24 小时";
    private const string UsageStatus = "本机记录状态";
    private const string RecordedRuns = "本机执行记录";
    private const string RecordedTime = "已测量的提供方耗时";
    private const string RecordedTokens = "本机记录的模型 Token";
    private const string UsageUnavailable = "无法读取本机记录。重新打开本页可重试。";
    private const string UsageLoading = "正在读取本机记录…";
    private const string UsageRefreshing = "正在刷新；当前显示 {0:g} 读取的记录。";
    private const string UsageStale = "本次读取失败。以下是 {0:g} 的上次读取结果，不代表当前用量。重新打开本页可重试。";
    private const string UsageCurrent = "已读取本机记录 · {0:g}";
    private const string UsagePartial = "已读取部分本机记录 · {0:g}（跳过 {1:N0} 条无法读取的记录）";
    private const string NoWorkspaceUsage = "此模式不读取本机工作区记录。";
    private Func<LocalUsageSummary>? _localUsageReader;
    private Func<LocalUsageSummary>? _localHourlyUsageReader;
    private CancellationTokenSource? _localUsageReadCancellation;
    private bool _localUsageWindowSubscribed;
    private bool _localUsageViewClosed;
    private object? _localUsageViewOwner;
    private int _localUsageVersion;
    private UsageSnapshot? _lastLocalUsage;

    private sealed record UsageSnapshot(LocalUsageSummary Summary, DateTimeOffset ReadAt, string Interval);

    internal void BindLocalUsageReader(Func<LocalUsageSummary> reader)
    {
        _localUsageReader = reader;
        _localHourlyUsageReader = null;
        _lastLocalUsage = null;
        // A late result from a different reader must not populate this workspace.
        CancelLocalUsageRead();
        if (!_localUsageWindowSubscribed)
        {
            _localUsageWindowSubscribed = true;
            FindDeviceRow(UsagePage, UsageInterval).PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(SettingRowViewModel.Value)) return;
                _lastLocalUsage = null;
                CancelLocalUsageRead();
                if (SelectedPage?.Name == UsagePage)
                    _ = RefreshLocalUsageAsync();
            };
        }
        if (SelectedPage?.Name == UsagePage)
        {
            ResetAccountUsage();
            _ = RefreshLocalUsageAsync();
        }
    }

    internal void BindLocalHourlyUsageReader(Func<LocalUsageSummary> reader)
    {
        if (_localUsageReader is null) return;
        _localHourlyUsageReader = reader;
        if (SelectedPage?.Name == UsagePage && FindDeviceRow(UsagePage, UsageInterval).Value == UsageTwentyFourHours)
        {
            _lastLocalUsage = null;
            _ = RefreshLocalUsageAsync();
        }
    }

    internal void AttachLocalUsageView(object owner)
    {
        if (ReferenceEquals(_localUsageViewOwner, owner)) return;
        var needsRefresh = _localUsageViewClosed || _localUsageViewOwner is not null;
        _localUsageViewOwner = owner;
        _localUsageViewClosed = false;
        if (SelectedPage?.Name == UsagePage) LoadLocalModelRates();
        if (needsRefresh && SelectedPage?.Name == UsagePage)
        {
            _lastLocalUsage = null;
            _ = RefreshLocalUsageAsync();
        }
    }

    internal void DetachLocalUsageView(object owner)
    {
        if (!ReferenceEquals(_localUsageViewOwner, owner)) return;
        _localUsageViewOwner = null;
        _localUsageViewClosed = true;
        RetireLocalModelRates();
        _lastLocalUsage = null;
        CancelLocalUsageRead();
    }

    private void CancelLocalUsageRead()
    {
        _localUsageVersion++;
        var cancellation = _localUsageReadCancellation;
        _localUsageReadCancellation = null;
        cancellation?.Cancel();
    }

    private static SettingsPage BuildUsagePage() => new(UsagePage, "用量",
    [
        new("本机工作区", [
            new SettingRowViewModel(UsageInterval, "仅统计本机已落盘的执行；24 小时时段截至最近一个完整 UTC 分钟。",
                UsageSevenDays, UsageSevenDays, UsageTwentyFourHours),
            SettingRowViewModel.Informational(UsageStatus, NoWorkspaceUsage),
            SettingRowViewModel.Informational(RecordedRuns, NoWorkspaceUsage),
            SettingRowViewModel.Informational(RecordedTime, NoWorkspaceUsage),
            SettingRowViewModel.Informational(RecordedTokens, NoWorkspaceUsage)
        ])
    ]);

    private static void SetMeasuredTokenHelp(SettingRowViewModel row, LocalUsageSummary summary)
    {
        if (summary.MeasuredTokens is { LimitExceeded: true })
        {
            row.SetInformationalHelp("模型 Token 记录超过显示限制，未提供部分总计。");
            return;
        }
        if (summary.MeasuredTokens is not { Models.Count: > 0 } measured)
        {
            row.SetInformationalHelp("没有完整的本机 Token 观测；不把缺失或部分观测当作零。");
            return;
        }
        static string Cache(decimal count, int known, int total) =>
            known == 0 ? "—" : $"{count:N0} ({known:N0}/{total:N0})";
        var lines = string.Join(Environment.NewLine, measured.Models.Select(model =>
            $"{model.Driver} · {model.ModelId}: {model.Input:N0} / {model.Output:N0} · " +
            $"{Cache(model.CacheRead, model.CacheReadRecords, model.Records)} / " +
            $"{Cache(model.CacheWrite, model.CacheWriteRecords, model.Records)}"));
        row.SetInformationalHelp("完整原生根轮次观测 {0:N0} 条 / 已开始记录 {1:N0} 条。观测不含部分数据、子代理或唤醒。仅供参考，不是账单或剩余额度。{2}模型：输入 / 输出 · 缓存读取 / 写入（已知条数/总条数；已包含在输入中）{2}{3}",
            measured.Models.Sum(model => model.Records), summary.StartedRuns, Environment.NewLine, lines);
    }

    private async Task RefreshLocalUsageAsync()
    {
        if (_localUsageViewClosed) return;
        var runs = FindDeviceRow(UsagePage, RecordedRuns);
        var time = FindDeviceRow(UsagePage, RecordedTime);
        var tokens = FindDeviceRow(UsagePage, RecordedTokens);
        var status = FindDeviceRow(UsagePage, UsageStatus);
        CancelLocalUsageRead();
        var version = _localUsageVersion;
        var interval = FindDeviceRow(UsagePage, UsageInterval).Value;
        var read = interval switch
        {
            UsageSevenDays => _localUsageReader,
            UsageTwentyFourHours => _localUsageReader is null ? null : _localHourlyUsageReader,
            _ => null
        };
        if (_lastLocalUsage?.Interval != interval) _lastLocalUsage = null;
        if (read is null)
        {
            var unavailable = _localUsageReader is null ? NoWorkspaceUsage : UsageUnavailable;
            status.SetInformationalHelp(unavailable);
            runs.SetInformationalHelp(unavailable);
            time.SetInformationalHelp(unavailable);
            tokens.SetInformationalHelp(unavailable);
            return;
        }
        if (_lastLocalUsage is { } previous)
            status.SetInformationalHelp(UsageRefreshing, previous.ReadAt.ToLocalTime());
        else
        {
            status.SetInformationalHelp(UsageLoading);
            runs.SetInformationalHelp(UsageLoading);
            time.SetInformationalHelp(UsageLoading);
            tokens.SetInformationalHelp(UsageLoading);
        }
        var cancellation = new CancellationTokenSource();
        _localUsageReadCancellation = cancellation;
        try
        {
            var summary = await Task.Run(read, cancellation.Token);
            if (version != _localUsageVersion || cancellation.IsCancellationRequested || _localUsageViewClosed || SelectedPage?.Name != UsagePage) return;
            var snapshot = new UsageSnapshot(summary, DateTimeOffset.UtcNow, interval);
            _lastLocalUsage = snapshot;
            if (summary.MalformedEvents > 0)
                status.SetInformationalHelp(UsagePartial, snapshot.ReadAt.ToLocalTime(), summary.MalformedEvents);
            else
                status.SetInformationalHelp(UsageCurrent, snapshot.ReadAt.ToLocalTime());
            runs.SetInformationalHelp("本机现存会话中有 {0:N0} 次已开始并落盘的提供方执行，不含导入记录或复制的历史。",
                summary.StartedRuns);
            if (summary.TimedRuns == 0)
                time.SetInformationalHelp("没有可用的耗时测量；不把缺失值当作零。");
            else
                time.SetInformationalHelp("{0:N0}/{1:N0} 次有测量，总计 {2:N3} 秒。不含准备、排队和本地保存耗时。",
                    summary.TimedRuns, summary.StartedRuns, summary.ProviderMilliseconds / 1000m);
            SetMeasuredTokenHelp(tokens, summary);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) when (exception is DbException or IOException or UnauthorizedAccessException)
        {
            if (version != _localUsageVersion || cancellation.IsCancellationRequested || _localUsageViewClosed || SelectedPage?.Name != UsagePage) return;
            if (_lastLocalUsage is { } stale)
            {
                status.SetInformationalHelp(UsageStale, stale.ReadAt.ToLocalTime());
                return;
            }
            status.SetInformationalHelp(UsageUnavailable);
            runs.SetInformationalHelp(UsageUnavailable);
            time.SetInformationalHelp(UsageUnavailable);
            tokens.SetInformationalHelp(UsageUnavailable);
        }
        finally
        {
            if (ReferenceEquals(_localUsageReadCancellation, cancellation))
                _localUsageReadCancellation = null;
            cancellation.Dispose();
        }
    }
}
