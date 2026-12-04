using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed record PickerContextWindow(string? Value, string Label, bool IsSelected);

public sealed partial class MainWindowViewModel
{
    private string? _selectedContextWindow;

    public ObservableCollection<PickerContextWindow> PickerContextWindows { get; } = [];
    public bool HasPickerContextWindows => PickerContextWindows.Count > 0;
    public bool ShowPickerOptions => HasEffortLevels || HasPickerContextWindows;

    private void RefreshPickerContext()
    {
        PickerContextWindows.Clear();
        if (SelectedModel is { Driver: ProviderDriverKind.Claude, ContextWindows: { Count: > 1 } windows } model)
        {
            var matched = _selectedContextWindow is not null && windows.Contains(_selectedContextWindow);
            var defaultLabel = model.DefaultContextWindow is { } value
                ? $"{UiText.T("默认")} ({value.ToUpperInvariant()})" : UiText.T("默认");
            PickerContextWindows.Add(new(null, defaultLabel, !matched));
            foreach (var window in windows.Distinct(StringComparer.Ordinal))
                PickerContextWindows.Add(new(window, window.ToUpperInvariant(), matched && window == _selectedContextWindow));
        }
        OnPropertyChanged(nameof(HasPickerContextWindows));
        OnPropertyChanged(nameof(ShowPickerOptions));
    }

    [RelayCommand]
    private void SelectContextWindow(PickerContextWindow window)
    {
        if (window.IsSelected || !PickerContextWindows.Contains(window) ||
            SelectedProvider is null || !IsPickerProviderAllowed(SelectedProvider)) return;
        _selectedContextWindow = window.Value;
        RefreshPickerContext();
        ApplyPickerSelection();
    }
}
