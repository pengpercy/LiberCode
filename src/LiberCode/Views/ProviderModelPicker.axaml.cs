using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ProviderModelPicker : UserControl
{
    private Window? _owner;
    private MainWindowViewModel? _workspace;
    private string? _highlighted;
    private KeyModifiers _modelModifiers;

    public ProviderModelPicker()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, HandlePickerKey, RoutingStrategies.Tunnel);
        ModelSearchField.TextChanged += (_, _) => ResetHighlight(preferCurrent: false);
        PickerContentSurface.PropertyChanged += (_, args) =>
        {
            if (args.Property == BoundsProperty)
                UpdateRoundedClip();
        };
    }

    private void UpdateRoundedClip()
    {
        var bounds = PickerContentSurface.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        PickerContentSurface.Clip = new RectangleGeometry(new Rect(bounds.Size), 10, 10);
    }

    public void FocusSearch() => Dispatcher.UIThread.Post(() =>
    {
        ModelSearchField.Focus();
        ResetHighlight(preferCurrent: true);
    }, DispatcherPriority.Loaded);

    internal bool IsSearchComposing => ModelSearchField.IsFocused && ModelSearchField.GetVisualDescendants().OfType<TextPresenter>()
        .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    internal void FocusEffort() => Dispatcher.UIThread.Post(() =>
    {
        if (DataContext is not MainWindowViewModel { IsModelPickerOpen: true }) return;
        var rows = EffortButtons();
        var row = rows.FirstOrDefault(button => button.DataContext is PickerEffort { IsSelected: true }) ?? rows.FirstOrDefault();
        if (row is not null)
        {
            row.Focus();
            row.BringIntoView();
        }
        else ModelSearchField.Focus();
    }, DispatcherPriority.Loaded);

    private void OnModelCommitted(bool hasLevels)
    {
        if (hasLevels) FocusEffort();
        else FocusSearch();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _workspace = DataContext as MainWindowViewModel;
        if (_workspace is not null) _workspace.PickerModelCommitted += OnModelCommitted;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        _owner = owner;
        owner.AddHandler(PointerPressedEvent, HandlePermissionPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.AddHandler(GotFocusEvent, HandlePermissionFocusChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        owner.AddHandler(LostFocusEvent, HandlePermissionFocusChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        owner.Deactivated += HandleOwnerDeactivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_workspace is not null) _workspace.PickerModelCommitted -= OnModelCommitted;
        _workspace = null;
        if (_owner is { } owner)
        {
            owner.RemoveHandler(PointerPressedEvent, HandlePermissionPointerPressed);
            owner.RemoveHandler(GotFocusEvent, HandlePermissionFocusChanged);
            owner.RemoveHandler(LostFocusEvent, HandlePermissionFocusChanged);
            owner.Deactivated -= HandleOwnerDeactivated;
            _owner = null;
        }
        _highlighted = null;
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
            workspace.PreviewRuntimeMode(OptionButtons<RadioButton>(PermissionsPanel).FirstOrDefault(button => button.IsFocused)?.Tag as string);
    }

    private void PreviewFocusedPermission(object? sender, FocusChangedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace && sender is RadioButton { Tag: string mode })
            workspace.PreviewRuntimeMode(mode);
    }

    private void RestoreFocusedPermission(object? sender, FocusChangedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace) workspace.PreviewRuntimeMode(null);
    }

    private void TogglePermissions(object? sender, RoutedEventArgs args) => OpenPermissions(toggle: true);

    internal void OpenPermissions(bool toggle = false)
    {
        if (DataContext is not MainWindowViewModel workspace) return;
        workspace.IsPermissionsPopoverOpen = !toggle || !workspace.IsPermissionsPopoverOpen;
        if (workspace.IsPermissionsPopoverOpen)
            Dispatcher.UIThread.Post(() =>
            {
                if (workspace.IsPermissionsPopoverOpen)
                    OptionButtons<RadioButton>(PermissionsPanel).FirstOrDefault(item => item.IsChecked == true)?.Focus();
            }, DispatcherPriority.Loaded);
    }

    private void PermissionPicked(object? sender, RoutedEventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        ClosePermissions();
        PermissionsTrigger.Focus();
    });

    private void EffortPicked(object? sender, RoutedEventArgs args) => FocusEffort();

    private static T[] OptionButtons<T>(Visual root) where T : Button => root.GetVisualDescendants().OfType<T>()
        .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled).ToArray();

    private Button[] EffortButtons() => OptionButtons<Button>(EffortRows);

    private Button[] SpeedButtons() => OptionButtons<Button>(SpeedRows)
        .Where(button => button.Focusable && button.DataContext is PickerSpeed).ToArray();

    private bool CanMoveBetweenEffortAndSpeed => DataContext is MainWindowViewModel
        { IsModelPickerOpen: true, IsPermissionsPopoverOpen: false };

    private void OpenProviders(object? sender, RoutedEventArgs args)
        => ShowProviderSettings(null);

    private void OpenSelectedProvider(object? sender, RoutedEventArgs args)
        => ShowProviderSettings((DataContext as MainWindowViewModel)?.BrowsingProvider?.Provider?.InstanceId);

    private void OpenUpdateProvider(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PickerUpdateNoticeRow notice })
            ShowProviderSettings(notice.InstanceId);
    }

    private void ShowProviderSettings(string? instanceId)
    {
        if (DataContext is MainWindowViewModel workspace)
        {
            workspace.IsModelPickerOpen = false;
            workspace.Settings.OpenProviderSettings(instanceId);
            workspace.IsSettingsOpen = true;
        }
    }

    private void ProviderPicked(object? sender, RoutedEventArgs args) => FocusSearch();

    private void CaptureModelModifiers(object? sender, PointerPressedEventArgs args) => _modelModifiers = args.KeyModifiers;

    private void ModelPicked(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace && sender is Button { DataContext: PickerModel model })
        {
            var additive = _modelModifiers.HasFlag(KeyModifiers.Shift);
            _modelModifiers = KeyModifiers.None;
            workspace.PickModel(model, additive);
            if (additive) FocusSearch();
        }
    }

    private void HighlightModelOnHover(object? sender, PointerEventArgs args)
    {
        if (sender is Button { DataContext: PickerModel model }) Highlight(PickerListEntry.ModelKey(model), scroll: false);
    }

    private void HighlightSectionOnHover(object? sender, PointerEventArgs args)
    {
        if (sender is Button { DataContext: PickerListEntry row }) Highlight(row.Key, scroll: false);
    }

    private void PickerSectionPicked(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace && sender is Button { DataContext: PickerListEntry row })
        {
            workspace.TogglePickerSection(row);
            ModelSearchField.Focus();
            Dispatcher.UIThread.Post(() => Highlight(row.Key, scroll: true), DispatcherPriority.Loaded);
        }
    }

    private void ResetHighlight(bool preferCurrent) => Dispatcher.UIThread.Post(() =>
    {
        if (DataContext is not MainWindowViewModel workspace) return;
        var row = (preferCurrent ? workspace.PickerRows.FirstOrDefault(item => item.Model is { IsSelected: true, IsSelectable: true }) : null)
            ?? workspace.PickerRows.FirstOrDefault(item => item.Model?.IsSelectable != false);
        if (row is not null) Highlight(row.Key, scroll: true);
        else _highlighted = null;
    }, DispatcherPriority.Loaded);

    private void Highlight(string key, bool scroll)
    {
        _highlighted = key;
        foreach (var button in ModelRows.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("pickerRow")))
        {
            var rowKey = button.DataContext switch
            {
                PickerModel model => PickerListEntry.ModelKey(model),
                PickerListEntry row => row.Key,
                _ => null
            };
            var isHighlighted = button.IsEffectivelyVisible && rowKey == key;
            button.Classes.Set("keyboardHighlight", isHighlighted);
            if (isHighlighted && scroll) button.BringIntoView();
        }
    }

    private void HandlePickerKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || DataContext is not MainWindowViewModel workspace || IsSearchComposing ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        if (workspace.IsPermissionsPopoverOpen && args.KeyModifiers == KeyModifiers.None &&
            args.Key is Key.Escape or Key.Tab)
        {
            args.Handled = true;
            ClosePermissions();
            PermissionsTrigger.Focus();
            return;
        }
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
        {
            args.Handled = true;
            workspace.IsModelPickerOpen = false;
            return;
        }

        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var modifiers = args.KeyModifiers;
        if (args.Key == Key.A && modifiers == (modifier | KeyModifiers.Shift))
        {
            OpenPermissions();
            args.Handled = true;
            return;
        }
        if (workspace.Settings.ResolvePickerShortcut(args, workspace.IsModelPickerOpen) is { } action)
        {
            if (action == ModelPickerShortcuts.Toggle) workspace.IsModelPickerOpen = false;
            else if (action == ModelPickerShortcuts.Effort) FocusEffort();
            else if (action is ModelPickerShortcuts.PreviousProvider or ModelPickerShortcuts.NextProvider)
            {
                var providers = workspace.PickerProviders;
                if (providers.Count == 0) return;
                var index = workspace.BrowsingProvider is { } provider ? providers.IndexOf(provider) : -1;
                var step = action == ModelPickerShortcuts.PreviousProvider ? providers.Count - 1 : 1;
                var next = (Math.Max(0, index) + step) % providers.Count;
                workspace.SelectProviderCommand.Execute(providers[next]);
                FocusSearch();
            }
            else if (ModelPickerShortcuts.JumpIndex(action) is { } jump)
            {
                // A configured jump belongs to the open picker even if a search
                // leaves that slot empty. Do not pass it back to other controls.
                if (jump < workspace.PickerModels.Count)
                    workspace.PickModel(workspace.PickerModels[jump], additive: false);
            }
            else return;
            args.Handled = true;
            return;
        }

        var focused = args.Source as Visual;
        if (focused is not null && ProviderRail.IsVisualAncestorOf(focused) && modifiers == KeyModifiers.None)
        {
            if (args.Key == Key.Right) FocusSearch();
            else if (args.Key is Key.Up or Key.Down)
                MoveFocus(OptionButtons<Button>(ProviderRail).Where(button => button.DataContext is PickerProvider).ToArray(), args.Key == Key.Down);
            else return;
            args.Handled = true;
            return;
        }
        if (focused is not null && PermissionsPanel.IsVisualAncestorOf(focused) && modifiers == KeyModifiers.None &&
            args.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            MoveFocus(OptionButtons<RadioButton>(PermissionsPanel), args.Key is Key.Right or Key.Down);
            args.Handled = true;
            return;
        }
        if (focused is not null && EffortRows.IsVisualAncestorOf(focused))
        {
            if (HandleEffortKey(args)) args.Handled = true;
            return;
        }
        if (CanMoveBetweenEffortAndSpeed && focused is not null && SpeedRows.IsVisualAncestorOf(focused) &&
            modifiers == KeyModifiers.None && args.Key == Key.Up && SpeedButtons().Any(button => button.IsFocused) &&
            EffortButtons().LastOrDefault(button => button.Focusable) is { } last && last.Focus())
        {
            last.BringIntoView();
            args.Handled = true;
            return;
        }
        if (!ModelSearchField.IsFocused) return;

        if (workspace.ShowPickerProviders &&
            ((args.Key == Key.Left && modifiers == KeyModifiers.None && workspace.ModelSearch.Length == 0) ||
             (args.Key == Key.Tab && modifiers == KeyModifiers.Shift)))
        {
            var provider = ProviderRail.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.DataContext is PickerProvider { IsSelected: true });
            if (provider is not null) { provider.Focus(); args.Handled = true; }
            return;
        }

        var rows = workspace.PickerRows.Where(row => row.Model?.IsSelectable != false).ToList();
        var selected = rows.FirstOrDefault(row => row.Key == _highlighted) ?? rows.FirstOrDefault();
        if (args.Key is Key.Down or Key.Up && modifiers == KeyModifiers.None && rows.Count > 0)
        {
            var index = selected is null ? 0 : rows.IndexOf(selected);
            var next = (index + (args.Key == Key.Up ? rows.Count - 1 : 1)) % rows.Count;
            Highlight(rows[next].Key, scroll: true);
        }
        else if (args.Key == Key.Enter && modifiers is KeyModifiers.None or KeyModifiers.Shift && selected is not null)
        {
            if (selected.Model is { } model)
            {
                workspace.PickModel(model, additive: modifiers == KeyModifiers.Shift);
                // Plain Enter commits the selection and leaves the chooser;
                // Shift+Enter still toggles the multi-selection in place.
                if (modifiers == KeyModifiers.None && workspace.SelectedProvider?.InstanceId == model.Provider.InstanceId &&
                    workspace.SelectedModel?.Id == model.Model.Id)
                    workspace.IsModelPickerOpen = false;
            }
            else
            {
                workspace.TogglePickerSection(selected);
                Dispatcher.UIThread.Post(() => Highlight(selected.Key, scroll: true), DispatcherPriority.Loaded);
            }
        }
        else if (args.Key == Key.Right && modifiers == KeyModifiers.None &&
                 ModelSearchField.CaretIndex == ModelSearchField.Text?.Length && ModelSearchField.SelectionStart == ModelSearchField.SelectionEnd)
        {
            if (selected?.Model is { IsSelected: false } model) workspace.PickModel(model, additive: false);
            else FocusEffort();
        }
        else return;
        args.Handled = true;
    }

    private bool HandleEffortKey(KeyEventArgs args)
    {
        if (args.KeyModifiers == KeyModifiers.None)
        {
            if (args.Key == Key.Left) { FocusSearch(); return true; }
            if (args.Key is Key.Up or Key.Down)
            {
                var effort = EffortButtons();
                if (args.Key == Key.Down && CanMoveBetweenEffortAndSpeed &&
                    effort.LastOrDefault(button => button.Focusable) is { IsFocused: true })
                {
                    var speeds = SpeedButtons();
                    var speed = speeds.FirstOrDefault(button => button.DataContext is PickerSpeed { IsSelected: true }) ??
                        speeds.FirstOrDefault();
                    if (speed?.Focus() == true)
                    {
                        speed.BringIntoView();
                        return true;
                    }
                }
                MoveFocus(effort, args.Key == Key.Down);
                return true;
            }
        }
        if (args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) || args.Key < Key.A || args.Key > Key.Z) return false;
        var rows = EffortButtons();
        var start = Array.FindIndex(rows, row => row.IsFocused) + 1;
        var match = rows.Skip(start).Concat(rows.Take(start)).FirstOrDefault(row => row.DataContext is PickerEffort level &&
            (level.DisplayLabel.StartsWith(args.Key.ToString(), StringComparison.OrdinalIgnoreCase) ||
             level.Value.StartsWith(args.Key.ToString(), StringComparison.OrdinalIgnoreCase)));
        if (match is null) return false;
        match.Focus();
        match.BringIntoView();
        return true;
    }

    private static void MoveFocus(Button[] rows, bool forward)
    {
        if (rows.Length == 0) return;
        var index = Array.FindIndex(rows, row => row.IsFocused);
        var target = rows[Math.Clamp(index + (forward ? 1 : -1), 0, rows.Length - 1)];
        target.Focus();
        target.BringIntoView();
    }
}
