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
    private const string ReferenceCosts = "本机手动费率参考估算";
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
    private LocalModelFilterRefresh? _retainedLocalModelFilter;

    // A local rate-panel refresh can carry an explicit filter identity, not a
    // choice object or previous snapshot. All other invalidations retire it.
    private sealed record LocalModelFilterRefresh(object Owner, string Interval,
        Func<LocalUsageSummary> Reader, LiberCode.Contracts.ProviderDriverKind Driver, string ModelId);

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

    private void CancelLocalUsageRead(LocalModelFilterRefresh? retain = null)
    {
        _localUsageVersion++;
        _retainedLocalModelFilter = retain;
        var cancellation = _localUsageReadCancellation;
        _localUsageReadCancellation = null;
        cancellation?.Cancel();
        RetireModelFilter();
    }

    private static SettingsPage BuildUsagePage() => new(UsagePage, "用量",
    [
        new("本机工作区", [
            new SettingRowViewModel(UsageInterval, "仅统计本机已落盘的执行；24 小时时段截至最近一个完整 UTC 分钟。",
                UsageSevenDays, UsageSevenDays, UsageTwentyFourHours),
            SettingRowViewModel.Informational(UsageStatus, NoWorkspaceUsage),
            SettingRowViewModel.Informational(RecordedRuns, NoWorkspaceUsage),
            SettingRowViewModel.Informational(RecordedTime, NoWorkspaceUsage),
            SettingRowViewModel.Informational(RecordedTokens, NoWorkspaceUsage),
            SettingRowViewModel.Informational(ReferenceCosts, NoWorkspaceUsage)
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
            if (summary.RejectedMeasuredTokenRows > 0)
                row.SetInformationalHelp("在已检查的完整原生 Token 候选中，有 {0:N0} 条因缺少必需字段、无效或不一致而跳过；统计可能不完整。{1}没有完整的本机 Token 观测；不把缺失或部分观测当作零。",
                    summary.RejectedMeasuredTokenRows, Environment.NewLine);
            else
                row.SetInformationalHelp("没有完整的本机 Token 观测；不把缺失或部分观测当作零。");
            return;
        }
        static string Cache(decimal count, int known, int total) =>
            known == 0 ? "—" : $"{count:N0} ({known:N0}/{total:N0})";
        var lines = string.Join(Environment.NewLine, measured.Models.Select(model =>
            $"{model.Driver} · {model.ModelId}: {model.Input:N0} / {model.Output:N0} · " +
            $"{Cache(model.CacheRead, model.CacheReadRecords, model.Records)} / " +
            $"{Cache(model.CacheWrite, model.CacheWriteRecords, model.Records)}"));
        if (summary.RejectedMeasuredTokenRows > 0)
            row.SetInformationalHelp("在已检查的完整原生 Token 候选中，有 {0:N0} 条因缺少必需字段、无效或不一致而跳过；统计可能不完整。{1}完整原生根轮次观测 {2:N0} 条 / 已开始记录 {3:N0} 条。观测不含部分数据、子代理或唤醒。仅供参考，不是账单或剩余额度。{1}模型：输入 / 输出 · 缓存读取 / 写入（已知条数/总条数；已包含在输入中）{1}{4}",
                summary.RejectedMeasuredTokenRows, Environment.NewLine, measured.Models.Sum(model => model.Records), summary.StartedRuns, lines);
        else
            row.SetInformationalHelp("完整原生根轮次观测 {0:N0} 条 / 已开始记录 {1:N0} 条。观测不含部分数据、子代理或唤醒。仅供参考，不是账单或剩余额度。{2}模型：输入 / 输出 · 缓存读取 / 写入（已知条数/总条数；已包含在输入中）{2}{3}",
                measured.Models.Sum(model => model.Records), summary.StartedRuns, Environment.NewLine, lines);
    }

    private static void SetReferenceCostHelp(SettingRowViewModel row, LocalUsageSummary usage)
    {
        if (usage.ReferenceCosts is not { } reference)
        {
            row.SetInformationalHelp(usage.MeasuredTokens is null
                ? "没有完整的本机 Token 观测；未提供参考估算。"
                : "本机参考估算不可用。");
            return;
        }
        switch (reference.Status)
        {
            case LocalReferenceCostStatus.ObservationLimit:
                row.SetInformationalHelp("Token 观测超过限制；未提供部分参考估算。");
                return;
            case LocalReferenceCostStatus.RatesUnreadable:
                row.SetInformationalHelp("本机已保存费率无法读取；未提供参考估算。");
                return;
        }
        var lines = string.Join(Environment.NewLine, reference.Rows.Select(model =>
        {
            var detail = model.Reason == LocalReferenceCostReason.Priced
                ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    UiText.T("USD {0}（未缓存输入 {1}；缓存读取 {2}；缓存写入 {3}；输出 {4}；缓存读取相对基础费率差额 {5}）"),
                    model.TotalUsd, model.UncachedInputUsd, model.CacheReadUsd, model.CacheWriteUsd,
                    model.OutputUsd, model.CacheReadDifferenceUsd)
                : UiText.T(model.Reason switch
                {
                    LocalReferenceCostReason.UnsupportedDriver => "未定价：此提供方的缓存分项尚未验证",
                    LocalReferenceCostReason.AmbiguousModel => "未定价：不同驱动使用同一模型 ID",
                    LocalReferenceCostReason.MissingRate => "未定价：没有完全匹配的手动费率",
                    LocalReferenceCostReason.IncompleteCounts => "未定价：缓存观测不完整、引导轮次或计数超限",
                    LocalReferenceCostReason.MissingCacheRates => "未定价：缓存费率留空",
                    _ => "未定价：计数不符合参考估算范围"
                });
            return $"{model.Driver} · {model.ModelId}: {detail}";
        }));
        row.SetInformationalHelp("所选时段本机已记录的完整原生根轮次 × 当前已保存的手动费率（仅 Claude 已验证分项）。不是实际费用、账单或账户总额；不汇总未定价项目。{0}{1}",
            Environment.NewLine, lines);
    }

    private async Task RefreshLocalUsageAsync(object? localRateOwner = null)
    {
        if (_localUsageViewClosed || localRateOwner is not null && !OwnsLocalModelRateView(localRateOwner)) return;
        var runs = FindDeviceRow(UsagePage, RecordedRuns);
        var time = FindDeviceRow(UsagePage, RecordedTime);
        var tokens = FindDeviceRow(UsagePage, RecordedTokens);
        var reference = FindDeviceRow(UsagePage, ReferenceCosts);
        var status = FindDeviceRow(UsagePage, UsageStatus);
        var wantedVersion = _localUsageVersion + 1;
        var interval = FindDeviceRow(UsagePage, UsageInterval).Value;
        var read = interval switch
        {
            UsageSevenDays => _localUsageReader,
            UsageTwentyFourHours => _localUsageReader is null ? null : _localHourlyUsageReader,
            _ => null
        };
        var retained = localRateOwner is not null && read is not null
            ? CaptureLocalModelFilterRefresh(localRateOwner, interval, read) : null;
        CancelLocalUsageRead(retained);
        if (wantedVersion != _localUsageVersion || _localUsageViewClosed || SelectedPage?.Name != UsagePage) return;
        var version = wantedVersion;
        if (_lastLocalUsage?.Interval != interval) _lastLocalUsage = null;
        bool OwnsRead() => version == _localUsageVersion && !_localUsageViewClosed && SelectedPage?.Name == UsagePage;
        if (read is null)
        {
            var unavailable = _localUsageReader is null ? NoWorkspaceUsage : UsageUnavailable;
            status.SetInformationalHelp(unavailable);
            if (!OwnsRead()) return;
            runs.SetInformationalHelp(unavailable);
            if (!OwnsRead()) return;
            time.SetInformationalHelp(unavailable);
            if (!OwnsRead()) return;
            tokens.SetInformationalHelp(unavailable);
            if (!OwnsRead()) return;
            reference.SetInformationalHelp(unavailable);
            return;
        }
        if (_lastLocalUsage is { } previous)
        {
            status.SetInformationalHelp(UsageRefreshing, previous.ReadAt.ToLocalTime());
            if (!OwnsRead()) return;
            // The filter is retired during refresh; restore the previous
            // interval's all-model text instead of leaving a hidden subset.
            SetMeasuredTokenHelp(tokens, previous.Summary);
        }
        else
        {
            status.SetInformationalHelp(UsageLoading);
            if (!OwnsRead()) return;
            runs.SetInformationalHelp(UsageLoading);
            if (!OwnsRead()) return;
            time.SetInformationalHelp(UsageLoading);
            if (!OwnsRead()) return;
            tokens.SetInformationalHelp(UsageLoading);
        }
        // Never display an older price projection as the current estimate.
        if (!OwnsRead()) return;
        reference.SetInformationalHelp(UsageLoading);
        if (!OwnsRead()) return;
        var cancellation = new CancellationTokenSource();
        _localUsageReadCancellation = cancellation;
        try
        {
            var summary = await Task.Run(read, cancellation.Token);
            if (version != _localUsageVersion || cancellation.IsCancellationRequested || _localUsageViewClosed || SelectedPage?.Name != UsagePage) return;
            var snapshot = new UsageSnapshot(summary, DateTimeOffset.UtcNow, interval);
            _lastLocalUsage = snapshot;
            bool Owns() => version == _localUsageVersion && !cancellation.IsCancellationRequested &&
                !_localUsageViewClosed && SelectedPage?.Name == UsagePage && ReferenceEquals(snapshot, _lastLocalUsage);
            if (summary.MalformedEvents > 0)
                status.SetInformationalHelp(UsagePartial, snapshot.ReadAt.ToLocalTime(), summary.MalformedEvents);
            else
                status.SetInformationalHelp(UsageCurrent, snapshot.ReadAt.ToLocalTime());
            if (!Owns()) return;
            runs.SetInformationalHelp("本机现存会话中有 {0:N0} 次已开始并落盘的提供方执行，不含导入记录或复制的历史。",
                summary.StartedRuns);
            if (!Owns()) return;
            if (summary.TimedRuns == 0)
                time.SetInformationalHelp("没有可用的耗时测量；不把缺失值当作零。");
            else
                time.SetInformationalHelp("{0:N0}/{1:N0} 次有测量，总计 {2:N3} 秒。不含准备、排队和本地保存耗时。",
                    summary.TimedRuns, summary.StartedRuns, summary.ProviderMilliseconds / 1000m);
            if (!Owns()) return;
            SetMeasuredTokenHelp(tokens, summary);
            if (!Owns()) return;
            SetReferenceCostHelp(reference, summary);
            if (!Owns()) return;
            PublishModelFilter(snapshot, version, retained);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) when (exception is DbException or IOException or UnauthorizedAccessException)
        {
            if (version != _localUsageVersion || cancellation.IsCancellationRequested || _localUsageViewClosed || SelectedPage?.Name != UsagePage) return;
            _retainedLocalModelFilter = null;
            reference.SetInformationalHelp("本机参考估算不可用。");
            if (!OwnsRead()) return;
            if (_lastLocalUsage is { } stale)
            {
                status.SetInformationalHelp(UsageStale, stale.ReadAt.ToLocalTime());
                return;
            }
            status.SetInformationalHelp(UsageUnavailable);
            if (!OwnsRead()) return;
            runs.SetInformationalHelp(UsageUnavailable);
            if (!OwnsRead()) return;
            time.SetInformationalHelp(UsageUnavailable);
            if (!OwnsRead()) return;
            tokens.SetInformationalHelp(UsageUnavailable);
        }
        finally
        {
            if (ReferenceEquals(_localUsageReadCancellation, cancellation))
            {
                _localUsageReadCancellation = null;
                _retainedLocalModelFilter = null;
            }
            cancellation.Dispose();
        }
    }
}
