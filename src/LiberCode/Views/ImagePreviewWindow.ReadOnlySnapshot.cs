using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LiberCode.Helpers;

namespace LiberCode.Views;

public partial class ImagePreviewWindow
{
    // A caller-owned, independently cloned cached snapshot. No source
    // callbacks capable of opening a file, URL, clipboard or draft edit.
    // Retire the modal's reference before returning to dispose the snapshot.
    internal static async Task ShowReadOnlySnapshotAsync(Window owner, Bitmap snapshot, string name, CancellationToken token)
    {
        if (token.IsCancellationRequested || !owner.IsActive || !owner.IsVisible) return;
        var window = new ImagePreviewWindow(snapshot, name, () => null, () => null, readOnly: true);
        try
        {
            window.ApplyInitialWindowSize(owner);
            DesktopWindowPlacement.Prepare(window, DesktopWindowPlacement.Kind.ImagePreview, owner);
            using var close = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (window.IsVisible) window.Close();
            }, DispatcherPriority.Send));
            if (token.IsCancellationRequested || !owner.IsActive || !owner.IsVisible) return;
            Task dialog;
            // Only synchronous admission may race a stale owner. Do not
            // suppress an unrelated fault from the running modal merely
            // because its owner is normally inactive while the dialog has focus.
            try { dialog = window.ShowDialog(owner); }
            catch (InvalidOperationException) when (token.IsCancellationRequested || !owner.IsActive || !owner.IsVisible) { return; }
            await dialog;
        }
        finally
        {
            window.Viewer.Source = null;
        }
    }
}
