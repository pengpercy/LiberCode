using System.Data.Common;
using Avalonia.Threading;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string HideAllSettledToolsRow = "隐藏已结束的普通工具调用";
    private const string HideAllSettledToolsHelp =
        "仅隐藏普通本机会话中已结束的工具详情；保留失败提示、进度和回复，不删除历史。不影响正在进行的工作。";

    // Independent exact-value preference, never part of the older composer
    // bundle. The generic settings row is an editor, not hiding authority.
    private SqliteOrchestrationEngine? _hideAllSettledToolsStore;
    private string? _hideAllSettledToolsRaw;
    private bool _hideAllSettledTools;
    private bool _bindingHideAllSettledTools;
    private bool _hideAllSettledToolsSubscribed;

    internal bool HideAllSettledTools => _hideAllSettledTools;
    internal event Action<SettingRowViewModel>? RejectedHideAllSettledToolsEdit;

    internal bool OwnsHideAllSettledToolsRow(SettingRowViewModel row) =>
        ReferenceEquals(row, FindDeviceRow(ChatPage, HideAllSettledToolsRow));

    internal bool RequiresRejectedHideAllSettledToggleReset(SettingRowViewModel row) =>
        OwnsHideAllSettledToolsRow(row) && !row.CanChangeToggle && !row.IsEnabled && !_hideAllSettledTools;

    internal void InitializeHideAllSettledTools(SqliteOrchestrationEngine? store)
    {
        var row = FindDeviceRow(ChatPage, HideAllSettledToolsRow);
        string? raw = null;
        var available = false;
        try { available = store is not null && store.TryReadHideAllSettledTools(out raw); }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { }

        _hideAllSettledToolsStore = available ? store : null;
        _hideAllSettledToolsRaw = available ? raw : null;
        _bindingHideAllSettledTools = true;
        try
        {
            row.CanChangeToggle = available;
            row.IsEnabled = available && raw == "true";
            row.SetInformationalHelp(available ? HideAllSettledToolsHelp : "此设备的工具详情设置不可用。");
        }
        finally { _bindingHideAllSettledTools = false; }
        PublishHideAllSettledTools(row.IsEnabled);
        if (_hideAllSettledToolsSubscribed) return;
        _hideAllSettledToolsSubscribed = true;
        row.PropertyChanged += (_, args) =>
        {
            if (!_bindingHideAllSettledTools && args.PropertyName == nameof(SettingRowViewModel.IsEnabled) &&
                row.IsEnabled != _hideAllSettledTools)
                SaveHideAllSettledTools(row);
        };
    }

    private void SaveHideAllSettledTools(SettingRowViewModel row)
    {
        var desired = row.IsEnabled;
        if (_hideAllSettledToolsStore is { } store && row.CanChangeToggle)
        {
            try
            {
                if (store.TryWriteHideAllSettledTools(_hideAllSettledToolsRaw, desired, out var observed))
                {
                    _hideAllSettledToolsRaw = observed;
                    PublishHideAllSettledTools(desired);
                    return;
                }
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { }
        }

        // No optimistic authority. Unavailable or stale reads do not enable
        // hiding from a peer, and uncertainty retires any local hiding receipt.
        _hideAllSettledToolsStore = null;
        _hideAllSettledToolsRaw = null;
        _bindingHideAllSettledTools = true;
        try
        {
            row.CanChangeToggle = false;
            row.IsEnabled = false;
            row.SetInformationalHelp("未能保存工具详情设置，将显示详情。重启应用后可重新读取已保存的设置。");
        }
        finally { _bindingHideAllSettledTools = false; }
        PublishHideAllSettledTools(false);
        RejectedHideAllSettledToolsEdit?.Invoke(row);
        // A native two-way toggle may still be finishing its binding callback.
        // Rebind the current row state, never a stale desired value.
        Dispatcher.UIThread.Post(() =>
        {
            var wasBinding = _bindingHideAllSettledTools;
            _bindingHideAllSettledTools = true;
            try { row.RefreshToggleState(); }
            finally { _bindingHideAllSettledTools = wasBinding; }
        });
    }

    private void PublishHideAllSettledTools(bool value)
    {
        if (_hideAllSettledTools == value) return;
        _hideAllSettledTools = value;
        OnPropertyChanged(nameof(HideAllSettledTools));
    }
}
