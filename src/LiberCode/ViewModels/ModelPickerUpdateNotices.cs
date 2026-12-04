using System.Collections.ObjectModel;
using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record PickerUpdateNoticeRow(string InstanceId, string Message);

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
            var message = string.Format(CultureInfo.CurrentUICulture,
                UiText.T("要使用 {0}，请将 {1} 更新至 v{2} 或更高版本。"), names, label, notice.MinimumVersion);
            PickerUpdateNotices.Add(new(provider.InstanceId, message));
        }
        OnPropertyChanged(nameof(HasPickerUpdateNotices));
    }
}
