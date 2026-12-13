using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    private async void OpenSentReview(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SentReviewChip chip, IsEffectivelyVisible: true } button ||
            TopLevel.GetTopLevel(button) is not Window owner || _workspace?.OwnsSentReview(chip) != true) return;
        args.Handled = true;
        // These labels are plain text, not a Markdown, hyperlink, or file preview surface.
        var close = new Button { Name = "CloseSentReview", Content = UiText.T("关闭"), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(close, Dock.Bottom);
        var body = new StackPanel
        {
            Spacing = 12, Margin = new Thickness(0, 0, 0, 12),
            Children =
            {
                new TextBlock { Text = chip.Label, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                new SelectableTextBlock { Text = chip.Comment.Note, TextWrapping = TextWrapping.Wrap },
                new SelectableTextBlock { Text = chip.Comment.Diff, Classes = { "mono" }, TextWrapping = TextWrapping.Wrap }
            }
        };
        var dialog = new Window
        {
            Name = "SentReviewDialog", Title = UiText.IsEnglish ? "Review comment" : "审查备注",
            Width = 620, Height = 360, MinWidth = 300, MinHeight = 200,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel { Margin = new Thickness(18), Children = { close, new ScrollViewer { Content = body } } }
        };
        close.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, key) =>
        {
            if (key.Key != Key.Escape) return;
            key.Handled = true;
            dialog.Close();
        };
        await dialog.ShowDialog(owner);
    }
}
