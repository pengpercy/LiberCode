using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class LocalModelRatesSettingsView : UserControl
{
    public LocalModelRatesSettingsView() => InitializeComponent();

    private bool TryOwner(out SettingsViewModel model, out Window owner)
    {
        model = DataContext as SettingsViewModel ?? null!;
        owner = TopLevel.GetTopLevel(this) as Window ?? null!;
        return model is not null && owner is not null && ReferenceEquals(owner.DataContext, model) &&
            owner.IsActive && owner.IsVisible && IsEffectivelyVisible;
    }

    private void AddRow(object? sender, RoutedEventArgs args)
    {
        if (TryOwner(out var model, out var owner)) model.AddLocalModelRate(owner);
    }
    private void SaveRows(object? sender, RoutedEventArgs args)
    {
        if (TryOwner(out var model, out var owner)) model.SaveLocalModelRates(owner);
    }
    private void ReloadRows(object? sender, RoutedEventArgs args)
    {
        if (TryOwner(out var model, out var owner)) model.ReloadLocalModelRates(owner);
    }
    private void ResetRow(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: LocalModelRateDraft row } && TryOwner(out var model, out var owner))
            model.RemoveLocalModelRate(owner, row);
    }
}
