using System.Collections.ObjectModel;
using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record ModelOrderSettingRow(string ModelId, string Label, bool IsFavorite, bool CanMoveUp, bool CanMoveDown);

public sealed partial class SettingsViewModel
{
    public ObservableCollection<ModelOrderSettingRow> ProviderModelOrderRows { get; } = [];
    internal Func<string, IReadOnlyList<string>>? ProviderModelOrderReader { get; set; }
    internal Action<string, IReadOnlyList<string>>? ProviderModelOrderWriter { get; set; }
    internal Func<ProviderInstanceInfo, ModelDescriptor, bool>? ProviderModelOrderIsFavorite { get; set; }
    private ProviderConfiguration? _providerOrderInitialConfiguration;
    public bool CanEditProviderModelOrder => !IsNewProvider && ProviderModelOrderRows.Count > 0 && ProviderModelOrderWriter is not null;

    private void RefreshProviderModelOrder()
    {
        ProviderModelOrderRows.Clear();
        if (!IsNewProvider && SelectedProvider is { } saved)
        {
            var provider = _draftDetection?.Instance is { Models.Count: > 0 } detected &&
                detected.Configuration == _providerOrderInitialConfiguration
                ? detected : _allProviders.FirstOrDefault(row => row.Instance.InstanceId == saved.Instance.InstanceId)?.Instance ?? saved.Instance;
            bool Favorite(ModelDescriptor model) => ProviderModelOrderIsFavorite?.Invoke(provider, model) == true;
            var ordered = ProviderModelOrdering.Sort(provider.Models.DistinctBy(model => model.Id), model => model.Id,
                ProviderModelOrderReader?.Invoke(provider.InstanceId), Favorite);
            for (var i = 0; i < ordered.Length; i++)
            {
                var model = ordered[i];
                ProviderModelOrderRows.Add(new(model.Id, model.Label, Favorite(model),
                    ProviderModelOrdering.AdjacentInGroup(ordered, i, -1, Favorite) >= 0,
                    ProviderModelOrdering.AdjacentInGroup(ordered, i, 1, Favorite) >= 0));
            }
        }
        OnPropertyChanged(nameof(CanEditProviderModelOrder));
    }

    [RelayCommand]
    private void MoveProviderModelUp(ModelOrderSettingRow? row) => MoveProviderModel(row, -1);

    [RelayCommand]
    private void MoveProviderModelDown(ModelOrderSettingRow? row) => MoveProviderModel(row, 1);

    [RelayCommand]
    private void ResetProviderModelOrder() => SaveProviderModelOrder([]);

    private void MoveProviderModel(ModelOrderSettingRow? row, int direction)
    {
        if (row is null) return;
        var rows = ProviderModelOrderRows.ToArray();
        var index = Array.IndexOf(rows, row);
        var adjacent = ProviderModelOrdering.AdjacentInGroup(rows, index, direction, item => item.IsFavorite);
        if (adjacent < 0) return;
        var order = rows.Select(item => item.ModelId).ToArray();
        (order[index], order[adjacent]) = (order[adjacent], order[index]);
        var saved = SelectedProvider is { } provider ? ProviderModelOrderReader?.Invoke(provider.Instance.InstanceId) : null;
        SaveProviderModelOrder(ProviderModelOrdering.PreserveHiddenSlots(saved ?? [], order));
    }

    private void SaveProviderModelOrder(IReadOnlyList<string> order)
    {
        if (!CanEditProviderModelOrder || SelectedProvider is not { } provider) return;
        try
        {
            ProviderModelOrderWriter?.Invoke(provider.Instance.InstanceId, order);
            RefreshProviderModelOrder();
        }
        catch (DbException)
        {
            ProviderFeedback = UiText.T("无法保存模型顺序。");
        }
    }
}

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, IReadOnlyList<string>> _providerModelOrders = new(StringComparer.Ordinal);

    private IReadOnlyList<string> ReadProviderModelOrder(string instanceId)
    {
        if (_providerModelOrders.TryGetValue(instanceId, out var order)) return order;
        try { return _providerModelOrders[instanceId] = PersistentEngine?.ReadModelOrder(instanceId) ?? []; }
        catch (DbException) { return []; }
    }

    private void WriteProviderModelOrder(string instanceId, IReadOnlyList<string> order)
    {
        PersistentEngine?.WriteModelOrder(instanceId, order);
        _providerModelOrders[instanceId] = order.ToArray();
        RefreshPicker();
    }

    private IReadOnlyList<ModelDescriptor> OrderedPickerModels(ProviderInstanceInfo provider)
    {
        var order = ReadProviderModelOrder(provider.InstanceId);
        return order.Count == 0 ? provider.Models : ProviderModelOrdering.Sort(provider.Models, model => model.Id, order);
    }
}
