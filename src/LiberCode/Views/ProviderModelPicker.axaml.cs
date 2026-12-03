using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ProviderModelPicker : UserControl
{
    private Window? _owner;

    public ProviderModelPicker()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, HandlePickerKey, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public void FocusSearch() => Dispatcher.UIThread.Post(() => ModelSearchField.Focus());

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        _owner = owner;
        owner.AddHandler(PointerPressedEvent, HandlePermissionPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.AddHandler(GotFocusEvent, HandlePermissionFocusChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        owner.AddHandler(LostFocusEvent, HandlePermissionFocusChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        owner.Deactivated += HandleOwnerDeactivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_owner is { } owner)
        {
            owner.RemoveHandler(PointerPressedEvent, HandlePermissionPointerPressed);
            owner.RemoveHandler(GotFocusEvent, HandlePermissionFocusChanged);
            owner.RemoveHandler(LostFocusEvent, HandlePermissionFocusChanged);
            owner.Deactivated -= HandleOwnerDeactivated;
            _owner = null;
        }
        ClosePermissions();
        base.OnDetachedFromVisualTree(e);
    }

    private bool IsPermissionTarget(object? target) => target is Visual visual &&
        (visual == PermissionsTrigger || PermissionsTrigger.IsVisualAncestorOf(visual) ||
         visual == PermissionsPanel || PermissionsPanel.IsVisualAncestorOf(visual));

    private void HandlePermissionPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (!IsPermissionTarget(args.Source)) ClosePermissions();
    }

    private void HandlePermissionFocusChanged(object? sender, FocusChangedEventArgs args)
    {
        if (args.NavigationMethod == NavigationMethod.Pointer || IsPermissionTarget(args.NewFocusedElement)) return;
        if (args.RoutedEvent == GotFocusEvent || args.NewFocusedElement is null) ClosePermissions();
    }

    private void HandleOwnerDeactivated(object? sender, EventArgs args) => ClosePermissions();

    private void ClosePermissions()
    {
        if (DataContext is MainWindowViewModel { IsPermissionsPopoverOpen: true } workspace)
            workspace.IsPermissionsPopoverOpen = false;
    }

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

        if (args.Key == Key.Escape && workspace.IsPermissionsPopoverOpen)
        {
            args.Handled = true;
            PermissionsTrigger.Focus();
            ClosePermissions();
            return;
        }
        if (args.Handled) return;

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
            args.Handled = true;
            workspace.IsModelPickerOpen = false;
        }
    }
}
