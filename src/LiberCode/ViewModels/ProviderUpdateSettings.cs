using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string ProviderUpdateChecksKey = "providers.enableUpdateChecks";
    private const string ProviderUpdateChecksLabel = "检查提供方更新";

    // Preview/in-memory fixtures do not fetch the live feed. Real profiles default
    // to enabled, as in T3, and keep last-good local cache data even when disabled.
    private bool ProviderUpdateChecksEnabled { get; set; }
    private SettingRowViewModel? _providerUpdateChecksRow;

    internal void BindProviderUpdateChecks(Func<string, string?> read, Action<string, string> write)
    {
        var row = FindDeviceRow("Maintenance", ProviderUpdateChecksLabel);
        _providerUpdateChecksRow = row;
        LanguageChanged += RefreshProviderManifestHelp;
        ProviderUpdateChecksEnabled = read(ProviderUpdateChecksKey) != "false";
        row.IsEnabled = ProviderUpdateChecksEnabled;
        row.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(SettingRowViewModel.IsEnabled)) return;
            ProviderUpdateChecksEnabled = row.IsEnabled;
            write(ProviderUpdateChecksKey, row.IsEnabled ? "true" : "false");
            RefreshProviderManifestHelp();
            _ = RefreshProviderStatusesAsync();
        };
        RefreshProviderManifestHelp();
    }

    private void RefreshProviderManifestHelp()
    {
        if (_providerUpdateChecksRow is not { } row) return;
        var status = _providerSetup.ModelManifestStatus;
        string detail;
        if (!ProviderUpdateChecksEnabled)
            detail = UiText.T("已关闭公开模型清单检查，将继续使用本机缓存或内置清单。");
        else if (!_allProviders.Any(provider => provider.Instance.Driver is ProviderDriverKind.Claude or ProviderDriverKind.Codex))
            detail = UiText.T("公开模型清单适用于已配置的 Codex 或 Claude 提供方。");
        else if (status.LastSuccessfulFetch is not { } lastSuccess)
            detail = UiText.T(status.LastRefreshFailed
                ? "公开模型清单刷新失败，继续使用内置清单。"
                : "公开模型清单尚未更新，当前使用内置清单。");
        else
            detail = string.Format(CultureInfo.CurrentCulture, UiText.T(status.LastRefreshFailed
                ? "公开模型清单刷新失败，继续使用上次有效的清单。上次成功：{0:g}。"
                : status.IsStale ? "公开模型清单缓存已过刷新期限。上次成功：{0:g}。"
                    : "公开模型清单上次刷新成功：{0:g}。"), lastSuccess.ToLocalTime());

        row.SetInformationalHelp("{0}\n{1}", UiText.T(row.Description), detail);
    }
}
