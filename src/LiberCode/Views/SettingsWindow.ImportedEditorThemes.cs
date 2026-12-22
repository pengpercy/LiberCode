using Avalonia;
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
    private Window? _importedThemeRemovalDialog;

    private async void ConfirmRemoveImportedTheme(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Name: "RemoveImportedThemeButton", IsEffectivelyVisible: true,
                IsEffectivelyEnabled: true, Parent: WrapPanel panel } invoker || !IsVisible ||
            !ReferenceEquals(TopLevel.GetTopLevel(invoker), this) || _importedThemeRemovalDialog is not null ||
            _settings is not { } owner || !ReferenceEquals(DataContext, owner) ||
            panel.Children.OfType<ComboBox>().FirstOrDefault(item => item.Name == "ImportedThemeSelector") is not { } selector ||
            !ReferenceEquals(selector.SelectedItem, owner.ChosenImportedEditorTheme) ||
            owner.CaptureImportedThemeRemoval() is not { } removal)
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
            ReferenceEquals(selector.SelectedItem, removal.Entry) && owner.OwnsImportedThemeRemoval(removal);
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
