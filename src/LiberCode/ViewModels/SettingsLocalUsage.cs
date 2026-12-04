using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string UsagePage = "Usage";
    private const string RecordedRuns = "本机执行记录";
    private const string RecordedTime = "已测量的提供方耗时";
    private const string UsageUnavailable = "无法读取本机记录。重新打开本页可重试。";
    private const string UsageLoading = "正在读取本机记录…";
    private const string NoWorkspaceUsage = "此模式不读取本机工作区记录。";
    private Func<LocalUsageSummary>? _localUsageReader;
    private int _localUsageVersion;

    internal void BindLocalUsageReader(Func<LocalUsageSummary> reader)
    {
        _localUsageReader = reader;
        if (SelectedPage?.Name == UsagePage)
            _ = RefreshLocalUsageAsync();
    }

    private static SettingsPage BuildUsagePage() => new(UsagePage, "用量",
    [
        new("本机工作区 · 最近 7 天", [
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
        var version = ++_localUsageVersion;
        if (_localUsageReader is not { } read)
        {
            runs.SetInformationalHelp(NoWorkspaceUsage);
            time.SetInformationalHelp(NoWorkspaceUsage);
            return;
        }
        runs.SetInformationalHelp(UsageLoading);
        time.SetInformationalHelp(UsageLoading);
        try
        {
            var summary = await Task.Run(read);
            if (version != _localUsageVersion) return;
            runs.SetInformationalHelp("本机现存会话中有 {0:N0} 次已开始并落盘的提供方执行，不含导入记录或复制的历史。",
                summary.StartedRuns);
            if (summary.TimedRuns == 0)
                time.SetInformationalHelp("没有可用的耗时测量；不把缺失值当作零。");
            else
                time.SetInformationalHelp("{0:N0}/{1:N0} 次有测量，总计 {2:N1} 秒。不含准备、排队和本地保存耗时。",
                    summary.TimedRuns, summary.StartedRuns, summary.ProviderMilliseconds / 1000.0);
        }
        catch (DbException)
        {
            if (version != _localUsageVersion) return;
            runs.SetInformationalHelp(UsageUnavailable);
            time.SetInformationalHelp(UsageUnavailable);
        }
    }
}
