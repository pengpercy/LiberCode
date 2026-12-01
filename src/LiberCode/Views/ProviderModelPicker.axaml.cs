using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ProviderModelPicker : UserControl
{
    public ProviderModelPicker() => InitializeComponent();

    public void FocusSearch() => Dispatcher.UIThread.Post(() => ModelSearchField.Focus());

    private void PreviewPermission(object? sender, PointerEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace && sender is RadioButton { Tag: string mode })
            workspace.PreviewRuntimeMode(mode);
    }

    private void RestorePermission(object? sender, PointerEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace)
            workspace.PreviewRuntimeMode(null);
    }

    private void OpenProviders(object? sender, RoutedEventArgs args)
        => ShowProviderSettings(null);

    private void OpenSelectedProvider(object? sender, RoutedEventArgs args)
        => ShowProviderSettings((DataContext as MainWindowViewModel)?.BrowsingProvider?.Provider?.InstanceId);

    private void ShowProviderSettings(string? instanceId)
    {
        if (DataContext is MainWindowViewModel workspace)
        {
            workspace.IsModelPickerOpen = false;
            workspace.Settings.OpenProviderSettings(instanceId);
            workspace.IsSettingsOpen = true;
        }
    }

    private void HandlePickerKey(object? sender, KeyEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace)
            return;

        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var index = args.Key - Key.D1;
        if (args.KeyModifiers == modifier && index is >= 0 and < 9 && index < workspace.PickerModels.Count)
        {
            workspace.SelectModelCommand.Execute(workspace.PickerModels[index]);
            args.Handled = true;
        }
        else if (args.Key == Key.Down && ModelSearchField.IsFocused &&
                 ModelRows.GetVisualDescendants().OfType<Button>().FirstOrDefault() is { } first)
        {
            first.Focus();
            args.Handled = true;
        }
        else if (args.Key == Key.Escape)
        {
            if (workspace.IsPermissionsPopoverOpen)
                workspace.IsPermissionsPopoverOpen = false;
            else
                workspace.IsModelPickerOpen = false;
            args.Handled = true;
        }
    }
}
