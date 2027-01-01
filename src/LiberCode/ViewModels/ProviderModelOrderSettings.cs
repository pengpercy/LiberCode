using System.Collections.ObjectModel;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record ModelOrderSettingRow(string ModelId, string Label, bool IsFavorite, bool CanMoveUp, bool CanMoveDown, bool IsHidden)
{
    internal string? NameOwner { get; init; }
    public bool CanEditDisplayName => NameOwner is not null;
    public string? DisplayNameDraft { get; set; }
    public string VisibilityLabel => UiText.T(IsHidden ? "显示" : "隐藏");
}

public sealed partial class SettingsViewModel
{
    public ObservableCollection<ModelOrderSettingRow> ProviderModelOrderRows { get; } = [];
    internal Func<string, IReadOnlyList<string>>? ProviderModelOrderReader { get; set; }
    internal Action<string, IReadOnlyList<string>>? ProviderModelOrderWriter { get; set; }
    internal Func<ProviderInstanceInfo, ModelDescriptor, bool>? ProviderModelOrderIsFavorite { get; set; }
    internal Func<string, IReadOnlyList<string>>? HiddenProviderModelsReader { get; set; }
    internal Func<string, string, bool, bool, bool?>? HiddenProviderModelsWriter { get; set; }
    internal Action<string, IReadOnlyList<string>>? RemoteHiddenProviderModelsWriter { get; set; }
    internal Func<ProviderInstanceInfo, ModelDescriptor, string?>? CustomNameReader { get; set; }
    internal Func<string, string, string, bool>? CustomNameWriter { get; set; }
    private ProviderConfiguration? _providerOrderInitialConfiguration;
    public bool CanEditProviderModelOrder => !IsNewProvider && ProviderModelOrderRows.Count > 0 && ProviderModelOrderWriter is not null;

    private void RefreshProviderModelOrder()
    {
        ProviderModelOrderRows.Clear();
        if (!IsNewProvider && SelectedProvider is { } saved)
        {
            var provider = CurrentModelOrderInventory(saved);
            bool Favorite(ModelDescriptor model) => ProviderModelOrderIsFavorite?.Invoke(provider, model) == true;
            var ordered = ProviderModelOrdering.Sort(provider.Models.DistinctBy(model => model.Id), model => model.Id,
                ProviderModelOrderReader?.Invoke(provider.InstanceId), Favorite);
            var hidden = HiddenProviderModelsReader?.Invoke(provider.InstanceId) ?? [];
            for (var i = 0; i < ordered.Length; i++)
            {
                var model = ordered[i];
                var name = CustomNameReader?.Invoke(provider, model);
                ProviderModelOrderRows.Add(new(model.Id, model.Label, Favorite(model),
                    ProviderModelOrdering.AdjacentInGroup(ordered, i, -1, Favorite) >= 0,
                    ProviderModelOrdering.AdjacentInGroup(ordered, i, 1, Favorite) >= 0, hidden.Contains(model.Id, StringComparer.Ordinal))
                {
                    NameOwner = name is null ? null : provider.InstanceId, DisplayNameDraft = name
                });
            }
        }
        OnPropertyChanged(nameof(CanEditProviderModelOrder));
    }

    private ProviderInstanceInfo CurrentModelOrderInventory(SettingsProvider saved) =>
        _draftDetection?.Instance is { Models.Count: > 0 } detected &&
            detected.Configuration == _providerOrderInitialConfiguration
        ? detected : _allProviders.FirstOrDefault(row => row.Instance.InstanceId == saved.Instance.InstanceId)?.Instance ?? saved.Instance;

    [RelayCommand]
    private void SaveCustomModelName(ModelOrderSettingRow? row)
    {
        if (row?.NameOwner is not { } instance || IsNewProvider || SelectedProvider?.Instance.InstanceId != instance ||
            !ProviderModelOrderRows.Any(current => ReferenceEquals(current, row)) || CustomNameWriter is null) return;
        try
        {
            if (CustomNameWriter(instance, row.ModelId, row.DisplayNameDraft ?? ""))
            {
                if (ProviderFeedback == UiText.T("无法保存自定义模型显示名。")) ProviderFeedback = "";
                RefreshProviderModelOrder();
                return;
            }
        }
        catch (DbException) { }
        ProviderFeedback = UiText.T("无法保存自定义模型显示名。");
    }

    [RelayCommand]
    private void ToggleProviderModelVisibility(ModelOrderSettingRow? row)
    {
        if (row is null || !ProviderModelOrderRows.Any(item => ReferenceEquals(item, row)) ||
            IsNewProvider || SelectedProvider is not { } provider) return;
        // This remains a local preference, but other-device inventories keep
        // their preexisting full-list callback; no new remote CAS or route.
        if (!string.IsNullOrEmpty(provider.Instance.Configuration?.RemoteHost))
        {
            if (RemoteHiddenProviderModelsWriter is null) return;
            var remoteInstance = provider.Instance.InstanceId;
            var hidden = (HiddenProviderModelsReader?.Invoke(remoteInstance) ?? []).ToHashSet(StringComparer.Ordinal);
            if (!hidden.Remove(row.ModelId)) hidden.Add(row.ModelId);
            try
            {
                RemoteHiddenProviderModelsWriter(remoteInstance, hidden.ToArray());
                RefreshProviderModelOrder();
            }
            catch (DbException)
            {
                ProviderFeedback = UiText.T("无法保存模型可见性。");
            }
            return;
        }
        if (HiddenProviderModelsWriter is null) return;
        var inventory = CurrentModelOrderInventory(provider);
        var instance = provider.Instance.InstanceId;
        if (!string.Equals(inventory.InstanceId, instance, StringComparison.Ordinal) ||
            inventory.Driver != provider.Instance.Driver ||
            !string.IsNullOrEmpty(inventory.Configuration?.RemoteHost) ||
            inventory.Models.Count(model => string.Equals(model.Id, row.ModelId, StringComparison.Ordinal)) != 1) return;
        try
        {
            var applied = HiddenProviderModelsWriter(instance, row.ModelId, row.IsHidden, !row.IsHidden);
            if (!ReferenceEquals(SelectedProvider, provider)) return;
            RefreshProviderModelOrder();
            if (applied is null)
                ProviderFeedback = UiText.T("无法保存模型可见性。");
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
    // A local display preference only. Keep provider descriptors, aliases and model IDs unchanged.
    private readonly Dictionary<string, string> _customNames = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<ProviderInstanceInfo, Dictionary<string, string>> _customNameKeys = new();

    private static bool PlainModelName(string name) => name.Length <= 80 && name.EnumerateRunes().All(rune =>
        rune != Rune.ReplacementChar && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or
            UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));

    private string? CustomNameKey(ProviderInstanceInfo provider, ModelDescriptor model)
    {
        // Only the configured ID fallback is editable. A discovered catalog name wins.
        if (model.Label != model.Id || provider.Configuration is not { RemoteHost: "", CustomModels.Length: > 0 })
            return null;
        var keys = _customNameKeys.GetValue(provider, static source => ProviderSetup.ConfiguredModels(source)
            .ToDictionary(item => item.Id, item => FormattableString.Invariant(
                $"composer.customModelName:{source.InstanceId.Length}:{source.InstanceId}{item.Id}"), StringComparer.Ordinal));
        return keys.GetValueOrDefault(model.Id);
    }

    private string? ReadCustomModelName(ProviderInstanceInfo provider, ModelDescriptor model)
    {
        if (PersistentEngine is not { } store || CustomNameKey(provider, model) is not { } key) return null;
        if (_customNames.TryGetValue(key, out var saved)) return saved;
        try
        {
            var raw = store.ReadSetting(key) ?? "";
            return _customNames[key] = PlainModelName(raw) ? raw.Trim() : "";
        }
        catch (DbException) { return null; }
    }

    private string PickerDisplayName(ProviderInstanceInfo? provider, ModelDescriptor model) =>
        provider is not null && ReadCustomModelName(provider, model) is { Length: > 0 } name ? name : model.Label;

    private bool WriteCustomModelName(string instanceId, string modelId, string text)
    {
        if (!PlainModelName(text) || PersistentEngine is not { } store ||
            Providers.FirstOrDefault(item => item.InstanceId == instanceId) is not { } provider ||
            provider.Models.FirstOrDefault(item => item.Id == modelId) is not { } model ||
            CustomNameKey(provider, model) is not { } key) return false;
        var name = text.Trim();
        store.WriteSetting(key, name);
        _customNames[key] = name;
        OnPropertyChanged(nameof(ActiveModelTriggerLabel));
        OnPropertyChanged(nameof(PickerEffortModelLabel));
        RefreshPicker();
        return true;
    }

    private readonly Dictionary<string, IReadOnlyList<string>> _hiddenProviderModels = new(StringComparer.Ordinal);

    private IReadOnlyList<string> ReadHiddenProviderModels(string instanceId)
    {
        if (_hiddenProviderModels.TryGetValue(instanceId, out var ids)) return ids;
        try { return _hiddenProviderModels[instanceId] = PersistentEngine?.ReadHiddenProviderModels(instanceId) ?? []; }
        catch (DbException) { return []; }
    }

    private bool IsProviderModelHidden(string instanceId, string modelId) =>
        ReadHiddenProviderModels(instanceId).Contains(modelId, StringComparer.Ordinal);

    // null: invalid/inaccessible observation; false: valid authoritative
    // readback/no mutation; true: explicit target committed.
    private bool? WriteHiddenProviderModels(string instanceId, string modelId, bool expectedHidden, bool desiredHidden)
    {
        if (PersistentEngine is { } store)
        {
            var result = store.SetHiddenProviderModel(instanceId, modelId, expectedHidden, desiredHidden);
            if (result.CurrentIds is not { } observed) return null;
            _hiddenProviderModels[instanceId] = observed.ToArray();
            RetireHiddenParallelModels(instanceId);
            // A stale target refreshes only current visibility. It never
            // launches work, retries a toggle or changes the selected model.
            if (!result.Applied)
            {
                RefreshPicker();
                return observed.Contains(modelId, StringComparer.Ordinal) == desiredHidden ? false : null;
            }
        }
        else
        {
            // Preserve existing nonpersistent picker behavior, with the same
            // exact desired bit rather than a whole-list replacement.
            var current = ReadHiddenProviderModels(instanceId);
            var hidden = current.Contains(modelId, StringComparer.Ordinal);
            if (hidden != expectedHidden || hidden == desiredHidden) return false;
            _hiddenProviderModels[instanceId] = desiredHidden ? current.Append(modelId).ToArray()
                : current.Where(id => !string.Equals(id, modelId, StringComparison.Ordinal)).ToArray();
            RetireHiddenParallelModels(instanceId);
        }
        // Only the explicitly edited model may change an existing selection.
        if (CurrentProject is not { IsRemote: true } && ActiveThread is { } thread && !IsRunning(thread) && !IsActiveThreadSettling &&
            ProvidersForProject(CurrentProject).FirstOrDefault(item => item.InstanceId == instanceId &&
                string.IsNullOrEmpty(item.Configuration?.RemoteHost) && IsPickerProviderAllowed(item)) is { } provider)
        {
            var selection = ResolveComposerPickerSelection(thread);
            if (selection.InstanceId == instanceId &&
                (ProviderModelAliasLookup.Resolve(provider, selection.ModelId)?.Id == modelId ||
                    SelectedProvider?.InstanceId == instanceId && SelectedModel?.Id == modelId))
                ApplyVisibleThreadModel(provider, selection);
        }
        else if (CurrentProject is not { IsRemote: true } && ActiveThread is null &&
            SelectedProvider is { } selected && selected.InstanceId == instanceId &&
            string.IsNullOrEmpty(selected.Configuration?.RemoteHost) && SelectedModel is { } current &&
            current.Id == modelId && desiredHidden)
        {
            if (AutomaticPickerModel(selected) is { } alternate)
                SetModel(selected, alternate, alternate.DefaultEffort);
            else ClearAutomaticPickerModel();
        }
        RefreshPicker();
        return true;
    }

    private void RetireHiddenParallelModels(string instanceId)
    {
        _parallelModels.RemoveAll(item => item.Provider.InstanceId == instanceId &&
            IsProviderModelHidden(instanceId, item.Model.Id));
        if (IsMultiModel && _parallelModels.Count == 0) IsMultiModel = false;
    }

    private void WriteRemoteHiddenProviderModels(string instanceId, IReadOnlyList<string> ids)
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
            if (AutomaticPickerModel(selected) is { } alternate)
                SetModel(selected, alternate, alternate.DefaultEffort);
            else ClearAutomaticPickerModel();
        }
        RefreshPicker();
    }

    private bool ApplyVisibleThreadModel(ProviderInstanceInfo provider, ModelSelection selection)
    {
        var model = ProviderModelAliasLookup.Resolve(provider, selection.ModelId);
        if (model is null || (!HasUsablePickerModels(provider) && !IsProviderModelHidden(provider.InstanceId, model.Id))) return false;
        if (!IsProviderModelHidden(provider.InstanceId, model.Id))
            SetModelCore(provider, model, selection.Effort, selection.ServiceTier, selection.Thinking,
                selection.Ultracode, restoreTier: true, contextWindow: selection.ContextWindow,
                preserveSavedEmptyClaudeEffort: PreservesSavedEmptyClaudeEffort(provider, model, selection));
        else if (AutomaticPickerModel(provider) is { } fallback && HasUsablePickerModels(provider))
            SetModel(provider, fallback, fallback.DefaultEffort);
        else
            PreserveUnavailablePickerSelection(selection, provider, model);
        return true;
    }

    private bool PreservesSavedEmptyClaudeEffort(ProviderInstanceInfo provider, ModelDescriptor model, ModelSelection selection) =>
        selection is { Effort: "", Driver: ProviderDriverKind.Claude,
            ServiceTier: null, Thinking: null, Ultracode: null, ContextWindow: null } &&
        provider.Driver == ProviderDriverKind.Claude && model.Driver == ProviderDriverKind.Claude &&
        provider.InstanceId == selection.InstanceId && model.Id == selection.ModelId &&
        string.IsNullOrEmpty(provider.Configuration?.RemoteHost) &&
        ActiveThread is { Status: ThreadStatus.Idle, Turns.Count: 0, ForkedFrom: null } thread &&
        thread.Selection == selection && !IsRunning(thread) && !IsActiveThreadSettling &&
        !_preparingProviderExecutions.ContainsKey(thread.ThreadId) && !_activeProviderExecutions.ContainsKey(thread.ThreadId) &&
        LocalThreadVisit(thread) is not null &&
        UniqueThreadVisitOwner(thread.ThreadId) is { Status: ThreadStatus.Idle, Turns.Count: 0, ForkedFrom: null } owner &&
        owner.Selection == selection;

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
