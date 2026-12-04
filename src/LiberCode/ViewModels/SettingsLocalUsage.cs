using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string UsagePage = "Usage";
    private const string UsageStatus = "本机记录状态";
    private const string RecordedRuns = "本机执行记录";
    private const string RecordedTime = "已测量的提供方耗时";
    private const string UsageUnavailable = "无法读取本机记录。重新打开本页可重试。";
    private const string UsageLoading = "正在读取本机记录…";
    private const string UsageRefreshing = "正在刷新；当前显示 {0:g} 读取的记录。";
    private const string UsageStale = "本次读取失败。以下是 {0:g} 的上次读取结果，不代表当前用量。重新打开本页可重试。";
    private const string UsageCurrent = "已读取本机记录 · {0:g}";
    private const string NoWorkspaceUsage = "此模式不读取本机工作区记录。";
    private Func<LocalUsageSummary>? _localUsageReader;
    private int _localUsageVersion;
    private UsageSnapshot? _lastLocalUsage;

    private sealed record UsageSnapshot(LocalUsageSummary Summary, DateTimeOffset ReadAt);

    internal void BindLocalUsageReader(Func<LocalUsageSummary> reader)
    {
        _localUsageReader = reader;
        _lastLocalUsage = null;
        // A late result from a different reader must not populate this workspace.
        _localUsageVersion++;
        if (SelectedPage?.Name == UsagePage)
            _ = RefreshLocalUsageAsync();
    }

    private static SettingsPage BuildUsagePage() => new(UsagePage, "用量",
    [
        new("本机工作区 · 最近 7 天", [
            SettingRowViewModel.Informational(UsageStatus, NoWorkspaceUsage),
            SettingRowViewModel.Informational(RecordedRuns, NoWorkspaceUsage),
            SettingRowViewModel.Informational(RecordedTime, NoWorkspaceUsage)
        ]),
        new("提供方账户", [
            SettingRowViewModel.Informational("Token、费用与账户限额",
                "LiberCode 尚未读取这些数据。本机执行次数和耗时不能用于推算剩余额度。")
        ])
    ]);

    private async Task RefreshLocalUsageAsync()
    {
        var runs = FindDeviceRow(UsagePage, RecordedRuns);
        var time = FindDeviceRow(UsagePage, RecordedTime);
        var status = FindDeviceRow(UsagePage, UsageStatus);
        var version = ++_localUsageVersion;
        if (_localUsageReader is not { } read)
        {
            status.SetInformationalHelp(NoWorkspaceUsage);
            runs.SetInformationalHelp(NoWorkspaceUsage);
            time.SetInformationalHelp(NoWorkspaceUsage);
            return;
        }
        if (_lastLocalUsage is { } previous)
            status.SetInformationalHelp(UsageRefreshing, previous.ReadAt.ToLocalTime());
        else
        {
            status.SetInformationalHelp(UsageLoading);
            runs.SetInformationalHelp(UsageLoading);
            time.SetInformationalHelp(UsageLoading);
        }
        try
        {
            var summary = await Task.Run(read);
            if (version != _localUsageVersion) return;
            var snapshot = new UsageSnapshot(summary, DateTimeOffset.UtcNow);
            _lastLocalUsage = snapshot;
            status.SetInformationalHelp(UsageCurrent, snapshot.ReadAt.ToLocalTime());
            runs.SetInformationalHelp("本机现存会话中有 {0:N0} 次已开始并落盘的提供方执行，不含导入记录或复制的历史。",
                summary.StartedRuns);
            if (summary.TimedRuns == 0)
                time.SetInformationalHelp("没有可用的耗时测量；不把缺失值当作零。");
            else
                time.SetInformationalHelp("{0:N0}/{1:N0} 次有测量，总计 {2:N1} 秒。不含准备、排队和本地保存耗时。",
                    summary.TimedRuns, summary.StartedRuns, summary.ProviderMilliseconds / 1000.0);
        }
        catch (Exception exception) when (exception is DbException or IOException or UnauthorizedAccessException)
        {
            if (version != _localUsageVersion) return;
            if (_lastLocalUsage is { } stale)
            {
                status.SetInformationalHelp(UsageStale, stale.ReadAt.ToLocalTime());
                return;
            }
            status.SetInformationalHelp(UsageUnavailable);
            runs.SetInformationalHelp(UsageUnavailable);
            time.SetInformationalHelp(UsageUnavailable);
        }
    }
}
