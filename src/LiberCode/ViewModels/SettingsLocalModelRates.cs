using System.Collections.ObjectModel;
using System.Data.Common;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class LocalModelRateDraft : ObservableObject
{
    public LocalModelRateDraft(LocalModelRate? existing = null)
    {
        IsNew = existing is null;
        if (existing is null) return;
        ModelId = existing.ModelId;
        Input = Format(existing.Input);
        Output = Format(existing.Output);
        CacheRead = Format(existing.CacheRead);
        CacheWrite = Format(existing.CacheWrite);
    }

    public bool IsNew { get; }
    [ObservableProperty] private string _modelId = "";
    [ObservableProperty] private string _input = "";
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private string _cacheRead = "";
    [ObservableProperty] private string _cacheWrite = "";
    private static string Format(decimal? value) => value?.ToString("0.############", CultureInfo.InvariantCulture) ?? "";
}

public sealed partial class SettingsViewModel
{
    private SqliteOrchestrationEngine? _localModelRateStore;
    private string? _localModelRateRaw;
    public ObservableCollection<LocalModelRateDraft> LocalModelRates { get; } = [];
    [ObservableProperty] private bool _localModelRatesAvailable;
    [ObservableProperty] private bool _localModelRatesEditable;
    [ObservableProperty] private string _localModelRateFeedback = "";

    internal void BindLocalModelRateStore(SqliteOrchestrationEngine store)
    {
        _localModelRateStore = store;
        LocalModelRatesAvailable = true;
        if (SelectedPage?.Name == UsagePage && _localUsageViewOwner is not null) LoadLocalModelRates();
    }

    private void RetireLocalModelRates()
    {
        _localModelRateRaw = null;
        LocalModelRatesEditable = false;
        LocalModelRates.Clear();
        LocalModelRateFeedback = "";
    }

    private void LoadLocalModelRates()
    {
        RetireLocalModelRates();
        if (_localModelRateStore is not { } store || _localUsageViewClosed ||
            _localUsageViewOwner is null || SelectedPage?.Name != UsagePage) return;
        try
        {
            var raw = store.ReadSetting(LocalModelRateTable.SettingKey);
            if (!LocalModelRateTable.TryRead(raw, out var rates))
            {
                LocalModelRateFeedback = UiText.T("本机模型费率记录无法读取；保留原记录。");
                return;
            }
            _localModelRateRaw = raw;
            foreach (var rate in rates) LocalModelRates.Add(new(rate));
            LocalModelRatesEditable = true;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            LocalModelRateFeedback = UiText.T("本机模型费率记录无法读取；保留原记录。");
        }
    }

    private bool OwnsLocalModelRateView(object owner) => _localModelRateStore is not null &&
        ReferenceEquals(_localUsageViewOwner, owner) && !_localUsageViewClosed && SelectedPage?.Name == UsagePage;

    internal void ReloadLocalModelRates(object owner)
    {
        if (!OwnsLocalModelRateView(owner)) return;
        LoadLocalModelRates();
        _ = RefreshLocalUsageAsync(owner);
    }

    internal void AddLocalModelRate(object owner)
    {
        if (!OwnsLocalModelRateView(owner) || !LocalModelRatesEditable) return;
        if (LocalModelRates.Count >= LocalModelRateTable.MaxRows)
        {
            LocalModelRateFeedback = UiText.T("最多保存 128 个本机模型费率。");
            return;
        }
        LocalModelRates.Add(new());
        LocalModelRateFeedback = "";
    }

    internal void RemoveLocalModelRate(object owner, LocalModelRateDraft row)
    {
        if (!OwnsLocalModelRateView(owner) || !LocalModelRatesEditable || !LocalModelRates.Remove(row)) return;
        LocalModelRateFeedback = UiText.T("待保存的费率重置。");
    }

    internal void SaveLocalModelRates(object owner)
    {
        if (!OwnsLocalModelRateView(owner) || !LocalModelRatesEditable || _localModelRateStore is not { } store) return;
        var rows = new List<LocalModelRate>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var draft in LocalModelRates)
        {
            var id = draft.ModelId?.Trim() ?? "";
            if (draft.ModelId is { Length: > 256 } || !LocalModelRateTable.ValidModelId(id) || !ids.Add(id) ||
                !LocalModelRateTable.TryRate(draft.Input, false, out var input) ||
                !LocalModelRateTable.TryRate(draft.Output, false, out var output) ||
                !LocalModelRateTable.TryRate(draft.CacheRead, true, out var read) ||
                !LocalModelRateTable.TryRate(draft.CacheWrite, true, out var write))
            {
                LocalModelRateFeedback = UiText.T("模型名称必须唯一；输入与输出费率必填，缓存费率可留空，使用非负十进制数。模型 ID 最多 256 字符，费率最多 24 字符。");
                return;
            }
            rows.Add(new(id, input!.Value, output!.Value, read, write));
        }
        try
        {
            if (!LocalModelRateTable.TrySave(store, _localModelRateRaw, rows, out _))
            {
                LocalModelRateFeedback = UiText.T("费率记录已变更；未保存，请重新读取后重试。");
                _ = RefreshLocalUsageAsync(owner);
                return;
            }
            LoadLocalModelRates();
            if (LocalModelRatesEditable) LocalModelRateFeedback = UiText.T("已保存本机自定义模型费率。");
            _ = RefreshLocalUsageAsync(owner);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            LocalModelRateFeedback = UiText.T("无法保存本机模型费率；未覆盖原记录。");
            _ = RefreshLocalUsageAsync(owner);
        }
    }
}
