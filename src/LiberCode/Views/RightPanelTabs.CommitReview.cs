using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void OpenCommitReviewClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel vm) vm.ToggleCommitReview();
    }

    private async void LoadCommitReviewClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel vm) await vm.LoadCommitReviewAsync(file: null);
    }

    private async void LoadRootCommitMetadataClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel vm) await vm.LoadCommitReviewAsync(file: null, metadataOnly: true);
    }

    private async void OpenCommitReviewFileClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel vm && sender is Button { DataContext: GitFileDiffEntry file })
            await vm.LoadCommitReviewAsync(file);
    }

    private async void OpenHistoryCommitReviewClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel vm && sender is Button { DataContext: GitBranchHistoryCommit commit })
            await vm.ReviewHistoryCommitAsync(commit);
    }
}
