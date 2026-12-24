using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private async void CopyVerifiedPullRequestLinkClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: PullRequestItemViewModel row } button ||
            !ReferenceEquals(button, CopyVerifiedPullRequestLink) ||
            _workspace is not { } workspace || workspace.CapturePrCopyLinkScope(row) is not { } scope ||
            TopLevel.GetTopLevel(button) is not Window owner || owner.Clipboard is not { } clipboard) return;

        bool Owns() => ReferenceEquals(workspace, _workspace) && ReferenceEquals(DataContext, workspace) &&
            ReferenceEquals(button.DataContext, row) && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            this.IsAttachedToVisualTree() && button.IsAttachedToVisualTree() && this.IsVisualAncestorOf(button) &&
            owner.IsVisible && owner.IsActive && ReferenceEquals(TopLevel.GetTopLevel(button), owner) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner) && ReferenceEquals(owner.Clipboard, clipboard) &&
            workspace.OwnsPrCopyLinkScope(scope);
        if (!Owns()) return;
        args.Handled = true;

        // Keep the original spelling and use the window's existing
        // clipboard coordinator. Starting observers can change ownership:
        // revalidate synchronously in its callback before any platform write.
        await WindowClipboardWrites.For(owner).TryCopyTextAsync(scope.Url, async text =>
        {
            if (!Owns()) throw new OperationCanceledException();
            await clipboard.SetTextAsync(text);
        });
    }
}
