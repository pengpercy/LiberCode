using System.Collections.ObjectModel;
using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record ModelOrderSettingRow(string ModelId, string Label, bool IsFavorite, bool CanMoveUp, bool CanMoveDown, bool IsHidden)
{
    public string VisibilityLabel => UiText.T(IsHidden ? "显示" : "隐藏");
}

public sealed partial class SettingsViewModel
{
    public ObservableCollection<ModelOrderSettingRow> ProviderModelOrderRows { get; } = [];
    internal Func<string, IReadOnlyList<string>>? ProviderModelOrderReader { get; set; }
    internal Action<string, IReadOnlyList<string>>? ProviderModelOrderWriter { get; set; }
    internal Func<ProviderInstanceInfo, ModelDescriptor, bool>? ProviderModelOrderIsFavorite { get; set; }
    internal Func<string, IReadOnlyList<string>>? HiddenProviderModelsReader { get; set; }
    internal Action<string, IReadOnlyList<string>>? HiddenProviderModelsWriter { get; set; }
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
            var hidden = HiddenProviderModelsReader?.Invoke(provider.InstanceId) ?? [];
            for (var i = 0; i < ordered.Length; i++)
            {
                var model = ordered[i];
                ProviderModelOrderRows.Add(new(model.Id, model.Label, Favorite(model),
                    ProviderModelOrdering.AdjacentInGroup(ordered, i, -1, Favorite) >= 0,
                    ProviderModelOrdering.AdjacentInGroup(ordered, i, 1, Favorite) >= 0, hidden.Contains(model.Id, StringComparer.Ordinal)));
            }
        }
        OnPropertyChanged(nameof(CanEditProviderModelOrder));
    }

    [RelayCommand]
    private void ToggleProviderModelVisibility(ModelOrderSettingRow? row)
    {
        if (row is null || !ProviderModelOrderRows.Any(item => ReferenceEquals(item, row)) ||
            IsNewProvider || SelectedProvider is not { } provider || HiddenProviderModelsWriter is null) return;
        var instance = provider.Instance.InstanceId;
        var hidden = (HiddenProviderModelsReader?.Invoke(instance) ?? []).ToHashSet(StringComparer.Ordinal);
        if (!hidden.Remove(row.ModelId)) hidden.Add(row.ModelId);
        try
        {
            HiddenProviderModelsWriter(instance, hidden.ToArray());
            RefreshProviderModelOrder();
        }
        catch (DbException)
        {
            ProviderFeedback = UiText.T("无法保存模型可见性。");
        }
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
    private readonly Dictionary<string, IReadOnlyList<string>> _hiddenProviderModels = new(StringComparer.Ordinal);

    private IReadOnlyList<string> ReadHiddenProviderModels(string instanceId)
    {
        if (_hiddenProviderModels.TryGetValue(instanceId, out var ids)) return ids;
        try { return _hiddenProviderModels[instanceId] = PersistentEngine?.ReadHiddenProviderModels(instanceId) ?? []; }
        catch (DbException) { return []; }
    }

    private bool IsProviderModelHidden(string instanceId, string modelId) =>
        ReadHiddenProviderModels(instanceId).Contains(modelId, StringComparer.Ordinal);

    private void WriteHiddenProviderModels(string instanceId, IReadOnlyList<string> ids)
    {
        PersistentEngine?.WriteHiddenProviderModels(instanceId, ids);
        _hiddenProviderModels[instanceId] = ids.ToArray();
        _parallelModels.RemoveAll(item => item.Provider.InstanceId == instanceId && IsProviderModelHidden(instanceId, item.Model.Id));
        if (IsMultiModel && _parallelModels.Count == 0) IsMultiModel = false;
        if (ActiveThread is { } thread && !IsRunning(thread) && !IsActiveThreadSettling &&
            ProvidersForProject(CurrentProject).FirstOrDefault(item => item.InstanceId == instanceId && IsPickerProviderAllowed(item)) is { } provider)
        {
            var selection = ResolveComposerPickerSelection(thread);
            if (selection.InstanceId == instanceId)
                ApplyVisibleThreadModel(provider, selection);
        }
        else if (ActiveThread is null && SelectedProvider is { } selected && selected.InstanceId == instanceId && SelectedModel is { } current &&
            IsProviderModelHidden(instanceId, current.Id))
        {
            if (OrderedPickerModels(selected).FirstOrDefault() is { } alternate)
                SetModel(selected, alternate, alternate.DefaultEffort);
            else
            {
                SelectedProvider = null;
                SelectedModel = null;
                SelectedEffort = "";
            }
        }
        RefreshPicker();
    }

    private bool ApplyVisibleThreadModel(ProviderInstanceInfo provider, ModelSelection selection)
    {
        var model = ProviderModelAliasLookup.Resolve(provider, selection.ModelId);
        if (model is null || (!HasUsablePickerModels(provider) && !IsProviderModelHidden(provider.InstanceId, model.Id))) return false;
        if (!IsProviderModelHidden(provider.InstanceId, model.Id))
            SetModel(provider, model, selection.Effort, selection.ServiceTier, selection.Thinking, selection.Ultracode, restoreTier: true, contextWindow: selection.ContextWindow);
        else if (OrderedPickerModels(provider).FirstOrDefault() is { } fallback && HasUsablePickerModels(provider))
            SetModel(provider, fallback, fallback.DefaultEffort);
        else
            PreserveUnavailablePickerSelection(selection, provider, model);
        return true;
    }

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
        var hidden = ReadHiddenProviderModels(provider.InstanceId);
        var visible = hidden.Count == 0 ? provider.Models : provider.Models.Where(model => !hidden.Contains(model.Id, StringComparer.Ordinal)).ToArray();
        return order.Count == 0 ? visible : ProviderModelOrdering.Sort(visible, model => model.Id, order);
    }
}
