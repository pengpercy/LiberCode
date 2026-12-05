using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ScheduledWebhookPanel : UserControl
{
    public ScheduledWebhookPanel() => InitializeComponent();

    private void CopyWebhookUrl(object? sender, RoutedEventArgs args) =>
        Copy((DataContext as ScheduledWebhookPanelViewModel)?.EndpointUrl);

    private void CopyWebhookSecret(object? sender, RoutedEventArgs args) =>
        Copy((DataContext as ScheduledWebhookPanelViewModel)?.OneTimeSecret);

    private async void Copy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(value); }
        catch (Exception) { /* Native clipboard failure must not log signing values. */ }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as ScheduledWebhookPanelViewModel)?.ForgetSecret();
        base.OnDetachedFromVisualTree(e);
    }
}
