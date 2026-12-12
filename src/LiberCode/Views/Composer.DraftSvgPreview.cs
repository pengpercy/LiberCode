using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private async void PreviewDraftSvg(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this) is not Window owner ||
            sender is not Button { DataContext: ComposerAttachment { CanPreviewDraftSvg: true } attachment } ||
            !workspace.Attachments.Contains(attachment))
            return;
        var context = workspace.ComposerContextId;
        var visit = workspace.ComposerDraftVisit;
        var image = new Image { Name = "DraftSvgRaster", Stretch = Stretch.Uniform };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = UiText.T("附件不可用"), IsVisible = false };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var retry = new Button { Name = "RetryDraftSvgButton", Content = UiText.T("重新读取附件"), IsVisible = false };
        retry.Classes.Add("soft");
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, Children = { status, retry }
        };
        var dialog = new Window
        {
            Title = attachment.DisplayName, Width = 480, Height = 345, MinWidth = 320, MinHeight = 220,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new Border
            {
                Padding = new Thickness(18), Child = new Grid { Children = { image, actions } }
            }
        };
        Bitmap? raster = null;
        var loading = false;
        var closed = false;
        dialog.Closed += (_, _) =>
        {
            closed = true;
            workspace.PropertyChanged -= DraftOwnerChanged;
            workspace.Attachments.CollectionChanged -= DraftAttachmentsChanged;
            DataContextChanged -= ComposerViewContextChanged;
            image.Source = null;
            raster?.Dispose();
        };
        workspace.PropertyChanged += DraftOwnerChanged;
        workspace.Attachments.CollectionChanged += DraftAttachmentsChanged;
        DataContextChanged += ComposerViewContextChanged;
        retry.Click += async (_, _) => await ReadCurrentDraft();
        dialog.Opened += async (_, _) => await ReadCurrentDraft();
        await dialog.ShowDialog(owner);

        bool OwnsDraft() => ReferenceEquals(DataContext, workspace) && workspace.ComposerContextId == context &&
            workspace.ComposerDraftVisit == visit && workspace.Attachments.Contains(attachment);

        void DraftOwnerChanged(object? _, PropertyChangedEventArgs change)
        {
            if (change.PropertyName is nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.ActiveThread)
                or nameof(MainWindowViewModel.DraftProject))
                CloseStalePreview();
        }

        void DraftAttachmentsChanged(object? _, NotifyCollectionChangedEventArgs change) => CloseStalePreview();
        void ComposerViewContextChanged(object? _, EventArgs change) => CloseStalePreview();

        void CloseStalePreview()
        {
            if (!closed && !OwnsDraft()) dialog.Close();
        }

        async Task ReadCurrentDraft()
        {
            if (closed || loading) return;
            if (!OwnsDraft()) { dialog.Close(); return; }
            loading = true;
            try
            {
                retry.IsEnabled = false;
                var loaded = await Task.Run(attachment.ReadDraftSvgPreview);
                if (closed || !OwnsDraft())
                {
                    loaded?.Dispose();
                    if (!closed) dialog.Close();
                    return;
                }
                var previous = raster;
                image.Source = raster = loaded;
                previous?.Dispose();
                status.IsVisible = retry.IsVisible = loaded is null;
                retry.IsEnabled = true;
                if (retry.IsVisible) retry.Focus();
            }
            finally { loading = false; }
        }
    }
}
