using CommunityToolkit.Mvvm.Input;

namespace LiberCode.ViewModels;

public sealed record PickerEffortBar(double Height, double Opacity);

public sealed partial class MainWindowViewModel
{
    private IReadOnlyList<PickerEffortBar> _pickerReasoningBars = [];
    public IReadOnlyList<PickerEffortBar> PickerReasoningBars => _pickerReasoningBars;
    public bool HasPickerReasoningBars => _pickerReasoningBars.Count > 0;

    // Capture the same catalog and draft visit as the visible palette. A
    // delayed Enter must not apply the former operation to a different draft.
    internal IRelayCommand? CreateEffortStep(int direction)
    {
        if (direction is not (-1 or 1) || ComposerContextId is not { } context ||
            SelectedProvider is not { } provider ||
            SelectedModel is not { EffortLevels.Count: > 1, ClaudeMachineEffortCap: null } model ||
            CurrentSelection() is not { } selection || PickerEfforts.Count < 2) return null;
        var visit = ComposerDraftVisit;
        var levels = PickerEfforts.ToArray();
        var index = Array.FindIndex(levels, item => item.IsSelected && item.Value == selection.Effort);
        if (index < 0) return null;
        var target = levels[(index + direction + levels.Length) % levels.Length];
        bool Available() => ComposerContextId == context && ComposerDraftVisit == visit &&
            CanWriteMainConversation && !IsActiveThreadRunning && !IsActiveThreadSettling && !IsOverlayOpen &&
            !IsMultiModel && !IsEditingQueuedPrompt && !HasProviderQuestion && !IsModelPickerOpen &&
            !IsLoadingPickerModelOptions && !AreSelectedModelOptionsUnknown && !IsOrchestrationClosing &&
            CurrentProject is { IsArchived: false } && ReferenceEquals(SelectedProvider, provider) &&
            ReferenceEquals(SelectedModel, model) &&
            SessionProviders.Any(current => ReferenceEquals(current, provider)) &&
            CurrentSelection() == selection && PickerEfforts.SequenceEqual(levels);

        return new RelayCommand(() =>
        {
            if (Available()) SelectEffort(target);
        }, Available);
    }

    private void RefreshPickerReasoningBars()
    {
        var bars = BuildPickerReasoningBars();
        if (_pickerReasoningBars.SequenceEqual(bars)) return;
        _pickerReasoningBars = bars;
        OnPropertyChanged(nameof(PickerReasoningBars));
        OnPropertyChanged(nameof(HasPickerReasoningBars));
    }

    // Derived solely from the visible reasoning choices. Speed, context, and
    // permission choices have their own presentation and never become bars.
    private IReadOnlyList<PickerEffortBar> BuildPickerReasoningBars()
    {
        if (AreSelectedModelOptionsUnknown || SelectedModel is not { EffortLevels.Count: > 0 } model ||
            IsNamedLevel(SelectedEffort)) return [];

        var levels = model.EffortLevels.Where(level => !string.IsNullOrWhiteSpace(level) && !IsNamedLevel(level))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (levels.Length is < 2 or > 7) return [];
        if (IsOffLevel(levels[^1])) Array.Reverse(levels);

        var selected = Array.IndexOf(levels, SelectedEffort);
        if (selected < 0) return [];
        var hasOff = IsOffLevel(levels[0]);
        var count = levels.Length - (hasOff ? 1 : 0);
        var filled = hasOff ? selected : selected + 1;
        var step = Math.Max(1, (int)Math.Round(6.0 / Math.Max(count - 1, 1), MidpointRounding.AwayFromZero));
        return Enumerable.Range(0, count)
            .Select(index => new PickerEffortBar(12 - (count - 1 - index) * step, index < filled ? 1 : 0.4))
            .ToArray();
    }

    private static bool IsNamedLevel(string id) => id is "ultracode" or "max" or "default" or "ultra" or "ultrathink";
    private static bool IsOffLevel(string id) => id is "off" or "none";
}
