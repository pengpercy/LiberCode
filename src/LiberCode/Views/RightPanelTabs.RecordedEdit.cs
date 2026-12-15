using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void ReturnFromPendingRecordedEdit(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PendingRecordedEditReview pending, IsEffectivelyVisible: true } button ||
            !this.IsVisualAncestorOf(button)) return;
        e.Handled = true;
        _workspace?.ReturnFromPendingRecordedEdit(pending);
    }

    private void ReturnToGitDiff(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RecordedEditReview review, IsEffectivelyVisible: true } button ||
            !this.IsVisualAncestorOf(button)) return;
        e.Handled = true;
        _workspace?.ReturnToGitDiff(review);
    }

    private async void OpenRecordedEditSource(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RecordedEditReview review, IsEffectivelyEnabled: true } button ||
            _workspace is not { } owner || TopLevel.GetTopLevel(button) is not Window window) return;
        bool Mounted() => ReferenceEquals(_workspace, owner) && ReferenceEquals(button.DataContext, review) &&
            this.IsVisualAncestorOf(button) && ReferenceEquals(TopLevel.GetTopLevel(button), window) && button.IsEffectivelyVisible;
        e.Handled = true;
        await owner.OpenRecordedEditSourceAsync(review, Mounted);
    }
}
