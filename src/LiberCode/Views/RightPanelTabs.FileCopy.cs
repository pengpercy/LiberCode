using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    // Owner-local platform seam used to verify denied/unavailable clipboards
    // without substituting the user interaction or the file/scope checks.
    public Func<string, Task<bool>>? InspectorClipboardWriter { get; set; }

    private async void CopyInspectorFile(object? sender, RoutedEventArgs args) => await CopyInspectorFileAsync(null);

    private async Task CopyInspectorFileAsync(SourceSelection? selection)
    {
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this) is not Window owner) return;
        bool ViewIsCurrent() => IsEffectivelyVisible && owner.IsVisible && ReferenceEquals(DataContext, workspace) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
            (selection is null || OwnsSourceSelection(selection));

        await workspace.CopyInspectorContentsAsync(ViewIsCurrent,
            text => ViewIsCurrent() ? WriteInspectorClipboardAsync(owner, text) : Task.FromResult(false), selection?.Text);
    }

    private async Task<bool> WriteInspectorClipboardAsync(Window owner, string text)
    {
        if (InspectorClipboardWriter is { } write) return await write(text);
        if (owner.Clipboard is not { } clipboard) return false;
        await clipboard.SetTextAsync(text);
        return true;
    }
}
