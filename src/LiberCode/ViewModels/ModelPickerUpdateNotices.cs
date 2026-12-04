using System.Collections.ObjectModel;
using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record PickerUpdateNoticeRow(string InstanceId, string Message, bool CanOpenSettings = true);

public sealed partial class MainWindowViewModel
{
    public ObservableCollection<PickerUpdateNoticeRow> PickerUpdateNotices { get; } = [];
    public bool HasPickerUpdateNotices => PickerUpdateNotices.Count > 0;

    private void RefreshPickerUpdateNotices(
        IReadOnlyList<ProviderInstanceInfo> available, ProviderInstanceInfo? browsing, string query)
    {
        PickerUpdateNotices.Clear();
        foreach (var provider in available)
        {
            if (query.Length == 0 && browsing?.InstanceId != provider.InstanceId) continue;
            if (ProviderModelUpdateNotice.Match(provider.ModelUpdateRequirements, query) is not { } notice) continue;
            var names = string.Join(UiText.IsEnglish ? ", " : "、", notice.ModelNames);
            var label = provider.Driver == ProviderDriverKind.Claude ? "Claude Code" : "Codex CLI";
            var channel = provider.ModelUpdateChannel;
            var channelLags = channel is not null && Version.TryParse(channel.LatestVersion, out var latest) &&
                Version.TryParse(notice.MinimumVersion, out var minimum) && latest < minimum;
            var message = channelLags
                ? string.Format(CultureInfo.CurrentUICulture,
                    UiText.T(channel!.Name == "claude-code"
                        ? "使用 {0} 需要 {1} v{2}。当前 Homebrew 稳定 cask 最高只有 v{3}，可改用 claude-code@latest 或等候更新。"
                        : "使用 {0} 需要 {1} v{2}。当前 Homebrew 安装渠道最高只有 v{3}，请换用其他安装渠道或等候更新。"),
                    names, label, notice.MinimumVersion, channel.LatestVersion)
                : string.Format(CultureInfo.CurrentUICulture,
                    UiText.T("要使用 {0}，请将 {1} 更新至 v{2} 或更高版本。"), names, label, notice.MinimumVersion);
            PickerUpdateNotices.Add(new(provider.InstanceId, message, !channelLags));
        }
        OnPropertyChanged(nameof(HasPickerUpdateNotices));
    }
}
