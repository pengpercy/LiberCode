using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    // Owner-local platform seam used to verify denied/unavailable clipboards
    // without substituting the user interaction or the file/scope checks.
    public Func<string, Task<bool>>? InspectorClipboardWriter { get; set; }

    private async void CopyInspectorFile(object? sender, RoutedEventArgs args) => await CopyInspectorFileAsync(null);

    private async Task CopyInspectorFileAsync(SourceSelection? selection, string? renderedLiteral = null,
        Func<bool>? ownsRendered = null)
    {
        if ((renderedLiteral is null) != (ownsRendered is null) ||
            (selection is not null && renderedLiteral is not null)) return;
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this) is not Window owner) return;
        var writes = WindowClipboardWrites.For(owner);
        var superseded = false;
        void Supersede() => superseded = true;
        bool ViewIsCurrent() => !superseded && IsEffectivelyVisible && owner.IsVisible && ReferenceEquals(DataContext, workspace) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
            (selection is null || (selection.Range is null || owner.IsActive) && OwnsSourceSelection(selection)) &&
            (ownsRendered is null || ownsRendered());

        // Subscribe before the VM publishes its busy state. Revoke only a
        // pending candidate, never a write already handed to the platform.
        writes.Starting += Supersede;
        try
        {
            await workspace.CopyInspectorContentsAsync(ViewIsCurrent, text =>
            {
                if (!ViewIsCurrent()) return Task.FromResult(false);
                writes.Starting -= Supersede;
                return WriteInspectorClipboardAsync(owner, selection?.Range is { } range ? selection.Text[range] : text);
            }, selection?.Text ?? renderedLiteral);
        }
        finally { writes.Starting -= Supersede; }
    }

    private async Task<bool> WriteInspectorClipboardAsync(Window owner, string text)
    {
        if (InspectorClipboardWriter is { } write)
        {
            WindowClipboardWrites.For(owner).NotifyStart();
            return await write(text);
        }
        return owner.Clipboard is { } clipboard &&
            await WindowClipboardWrites.TryCopyTextAsync(owner, clipboard, text);
    }
}
