using System.ComponentModel;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string ProviderUpdateChecksKey = "providers.enableUpdateChecks";
    private const string ProviderUpdateChecksLabel = "检查提供方更新";

    // Preview/in-memory fixtures do not fetch the live feed. Real profiles default
    // to enabled, as in T3, and keep last-good local cache data even when disabled.
    private bool ProviderUpdateChecksEnabled { get; set; }

    internal void BindProviderUpdateChecks(Func<string, string?> read, Action<string, string> write)
    {
        var row = FindDeviceRow("Maintenance", ProviderUpdateChecksLabel);
        ProviderUpdateChecksEnabled = read(ProviderUpdateChecksKey) != "false";
        row.IsEnabled = ProviderUpdateChecksEnabled;
        row.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(SettingRowViewModel.IsEnabled)) return;
            ProviderUpdateChecksEnabled = row.IsEnabled;
            write(ProviderUpdateChecksKey, row.IsEnabled ? "true" : "false");
            _ = RefreshProviderStatusesAsync();
        };
    }
}
