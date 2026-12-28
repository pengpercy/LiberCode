using System.Globalization;
using LiberCode.Helpers;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LiberCode.ViewModels;
using Avalonia.Platform.Storage;

namespace LiberCode.Views;

public partial class SettingsWindow
{
    // Headless acceptance replaces only the chooser; the modal still opens
    // and reads the returned real local IStorageFile through its normal path.
    internal Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>>? ImportedThemeFileChooser { get; set; }

    private async void OpenImportedEditorTheme(object? sender, RoutedEventArgs args)
    {
        if (!IsVisible || _settings is not { CanImportEditorThemes: true } owner) return;
        if (OwnedWindows.OfType<ImportedThemeImportWindow>().Any(window => window.IsVisible)) return;
        var dialog = new ImportedThemeImportWindow(owner,
            () => IsVisible && ReferenceEquals(_settings, owner) && ReferenceEquals(DataContext, owner),
            ImportedThemeFileChooser);
        await dialog.ShowDialog(this);
    }
    private Window? _importedThemeEditDialog;

    private async void EditImportedTheme(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Name: "EditImportedThemeButton", IsEffectivelyVisible: true,
                IsEffectivelyEnabled: true, Parent: WrapPanel panel } invoker || !IsVisible ||
            !ReferenceEquals(TopLevel.GetTopLevel(invoker), this) || _importedThemeEditDialog is not null ||
            _importedThemeRemovalDialog is not null || _settings is not { } owner || !ReferenceEquals(DataContext, owner) ||
            panel.Children.OfType<ComboBox>().FirstOrDefault(item => item.Name == "ImportedThemeSelector") is not { } selector ||
            selector.SelectedItem is not ImportedEditorTheme selection || selection != owner.ChosenImportedEditorTheme ||
            owner.CaptureImportedThemeEdit() is not { } edit || selection != edit.Entry)
            return;

        var name = new TextBox { Name = "EditImportedThemeName", Text = edit.Entry.Name, MaxLength = 80 };
        var color = new TextBox { Name = "EditImportedThemeCanvas", Text = $"#{edit.Entry.CanvasRgb:X6}", MaxLength = 7 };
        var status = new TextBlock { Name = "EditImportedThemeStatus", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(name, UiText.T("名称"));
        AutomationProperties.SetName(color, UiText.T("画布颜色 (#RRGGBB)"));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var cancel = new Button { Name = "CancelEditImportedTheme", Content = UiText.T("取消"), IsCancel = true };
        var save = new Button { Name = "SaveEditedImportedTheme", Content = UiText.T("保存"), Classes = { "primary" } };
        var dialog = new Window
        {
            Name = "EditImportedThemeDialog", Title = UiText.T("编辑主题"), Width = 420,
            CanResize = false, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 10, Children =
                {
                    new TextBlock { Text = UiText.T("名称") }, name,
                    new TextBlock { Text = UiText.T("画布颜色 (#RRGGBB)") }, color, status,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { cancel, save } }
                }
            }
        };
        _importedThemeEditDialog = dialog;
        var ownershipLost = false;
        bool Owns() => !ownershipLost && IsVisible && ReferenceEquals(_settings, owner) &&
            ReferenceEquals(DataContext, owner) && ReferenceEquals(_importedThemeEditDialog, dialog) &&
            invoker.IsEffectivelyVisible && ReferenceEquals(invoker.Parent, panel) && ReferenceEquals(selector.Parent, panel) &&
            ReferenceEquals(TopLevel.GetTopLevel(invoker), this) &&
            selector.SelectedItem is ImportedEditorTheme selected && selected == edit.Entry && owner.OwnsImportedThemeEdit(edit);
        void LoseOwner(object? source, EventArgs args) => ownershipLost = true;
        void VisibilityChanged(object? source, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == IsVisibleProperty && !IsVisible) ownershipLost = true;
        }
        void OwnerChanged(object? source, System.ComponentModel.PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(SettingsViewModel.SelectedPage) ||
                change.PropertyName == nameof(SettingsViewModel.ChosenImportedEditorTheme) ||
                change.PropertyName == nameof(SettingsViewModel.ImportedEditorThemes)) ownershipLost = true;
        }
        void SelectedChanged(object? source, SelectionChangedEventArgs change) => ownershipLost = true;

        DataContextChanged += LoseOwner;
        Closed += LoseOwner;
        PropertyChanged += VisibilityChanged;
        owner.PropertyChanged += OwnerChanged;
        selector.SelectionChanged += SelectedChanged;
        dialog.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            // Keep Avalonia's natural focus or a user's existing dialog
            // focus. Only supply the initial name focus when this exact
            // active owned modal has no actual focused visual of its own.
            if (dialog.IsActive && dialog.IsVisible && Owns() &&
                (dialog.FocusManager?.GetFocusedElement() is not Visual focused ||
                    !ReferenceEquals(TopLevel.GetTopLevel(focused), dialog)))
                name.Focus();
        }, DispatcherPriority.Input);
        cancel.Click += (_, _) => dialog.Close();
        save.Click += (_, _) =>
        {
            if (!dialog.IsVisible || !dialog.IsActive || !Owns())
            {
                dialog.Close();
                return;
            }
            var raw = color.Text;
            if (!ImportedEditorTheme.TryNormalizeName(name.Text, out var normalized) ||
                raw is not { Length: 7 } || raw[0] != '#' ||
                !uint.TryParse(raw.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            {
                status.Text = UiText.T("主题名称或颜色无效。");
                return;
            }
            if (owner.TryEditImportedEditorTheme(edit, new(normalized, rgb)))
                dialog.Close();
            else
                status.Text = UiText.T("无法保存主题，名称可能重复或主题已更改。");
        };
        try { await dialog.ShowDialog(this); }
        finally
        {
            DataContextChanged -= LoseOwner;
            Closed -= LoseOwner;
            PropertyChanged -= VisibilityChanged;
            owner.PropertyChanged -= OwnerChanged;
            selector.SelectionChanged -= SelectedChanged;
            if (ReferenceEquals(_importedThemeEditDialog, dialog)) _importedThemeEditDialog = null;
        }
    }

    private Window? _importedThemeRemovalDialog;

    private async void ConfirmRemoveImportedTheme(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Name: "RemoveImportedThemeButton", IsEffectivelyVisible: true,
                IsEffectivelyEnabled: true, Parent: WrapPanel panel } invoker || !IsVisible ||
            !ReferenceEquals(TopLevel.GetTopLevel(invoker), this) || _importedThemeRemovalDialog is not null ||
            _settings is not { } owner || !ReferenceEquals(DataContext, owner) ||
            panel.Children.OfType<ComboBox>().FirstOrDefault(item => item.Name == "ImportedThemeSelector") is not { } selector ||
            selector.SelectedItem is not ImportedEditorTheme selection || selection != owner.ChosenImportedEditorTheme ||
            owner.CaptureImportedThemeRemoval() is not { } removal || selection != removal.Entry)
            return;

        var cancel = new Button
        {
            Name = "CancelRemoveImportedTheme", Content = UiText.T("取消"), IsCancel = true
        };
        var confirm = new Button
        {
            Name = "ConfirmRemoveImportedTheme", Content = UiText.T("移除主题"),
            Classes = { "primary" }, IsDefault = false
        };
        var dialog = new Window
        {
            Name = "RemoveImportedThemeConfirmation", Title = UiText.T("移除主题"), Width = 420,
            CanResize = false, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 10, Children =
                {
                    new TextBlock { Text = removal.Entry.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = UiText.T("仅从应用中移除此主题，不会删除原始文件。"), TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { cancel, confirm } }
                }
            }
        };
        _importedThemeRemovalDialog = dialog;
        var ownershipLost = false;
        bool Owns() => !ownershipLost && IsVisible && ReferenceEquals(_settings, owner) &&
            ReferenceEquals(DataContext, owner) && ReferenceEquals(_importedThemeRemovalDialog, dialog) &&
            invoker.IsEffectivelyVisible && ReferenceEquals(invoker.Parent, panel) && ReferenceEquals(selector.Parent, panel) &&
            ReferenceEquals(TopLevel.GetTopLevel(invoker), this) &&
            selector.SelectedItem is ImportedEditorTheme selected && selected == removal.Entry &&
            owner.OwnsImportedThemeRemoval(removal);
        void LoseOwner(object? source, EventArgs eventArgs) => ownershipLost = true;
        void VisibilityChanged(object? source, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == IsVisibleProperty && !IsVisible) ownershipLost = true;
        }
        DataContextChanged += LoseOwner;
        Closed += LoseOwner;
        PropertyChanged += VisibilityChanged;
        dialog.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible && Owns()) cancel.Focus();
        }, DispatcherPriority.Input);
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(dialog.IsVisible && dialog.IsActive && Owns());
        try
        {
            if (await dialog.ShowDialog<bool>(this) && Owns())
                owner.TryRemoveImportedEditorTheme(removal);
        }
        finally
        {
            DataContextChanged -= LoseOwner;
            Closed -= LoseOwner;
            PropertyChanged -= VisibilityChanged;
            if (ReferenceEquals(_importedThemeRemovalDialog, dialog)) _importedThemeRemovalDialog = null;
        }
    }
}
