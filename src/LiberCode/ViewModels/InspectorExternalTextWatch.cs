using Avalonia.Threading;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class InspectorExternalTextWatch(FileSystemWatcher watcher, InspectorEditKey key,
        CancellationTokenSource editOwner, CancellationToken token, long visit)
    {
        internal readonly FileSystemWatcher Watcher = watcher;
        internal readonly InspectorEditKey Key = key;
        internal readonly CancellationTokenSource EditOwner = editOwner;
        internal readonly CancellationToken Token = token;
        internal readonly long Visit = visit;
        internal int Version;
        internal int Queued;
    }

    private InspectorExternalTextWatch? _inspectorExternalTextWatch;

    partial void OnIsInspectorTextEditingChanged(bool value)
    {
        if (value)
        {
            // A later return to the preview must not replay an explicit
            // viewport request captured before this editor took ownership.
            _inspectorSourceReveal = null;
            ClearSourceRangeReview();
        }
        else NotifySourceRangeReview();
        RefreshInspectorSvgScope();
        RefreshInspectorHtmlScope();
        RefreshInspectorExternalTextWatch();
        RefreshObservedInspectorSource();
    }

    private void RefreshInspectorExternalTextWatch()
    {
        StopInspectorExternalTextWatch();
        if (!ProjectContentSearch.IsSupported || !IsRightPanelOpen || !IsFilesTab || !IsInspectorTextEditing ||
            CurrentProject is not { IsRemote: false, IsArchived: false } || IsOrchestrationClosing ||
            _inspectorEditKey is not { } key || CaptureInspectorEditKey() != key ||
            _inspectorEditSnapshot is not { } snapshot || Path.GetDirectoryName(snapshot.FilePath) is not { } folder ||
            _inspectorEditCancellation is not { IsCancellationRequested: false } edit) return;
        try
        {
            var watch = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false
            };
            var owner = new InspectorExternalTextWatch(watch, key, edit, edit.Token, ComposerDraftVisit);
            _inspectorExternalTextWatch = owner;
            watch.Changed += (_, args) =>
            {
                if (!string.Equals(args.FullPath, snapshot.FilePath, StringComparison.Ordinal)) return;
                Interlocked.Increment(ref owner.Version);
                QueueInspectorExternalTextWatch(owner);
            };
            watch.Error += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_inspectorExternalTextWatch, owner)) StopInspectorExternalTextWatch();
            });
            watch.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            StopInspectorExternalTextWatch();
        }
    }

    private void QueueInspectorExternalTextWatch(InspectorExternalTextWatch owner)
    {
        if (owner.Token.IsCancellationRequested || Interlocked.Exchange(ref owner.Queued, 1) != 0) return;
        Dispatcher.UIThread.Post(() => _ = ObserveInspectorExternalTextAsync(owner));
    }

    private async Task ObserveInspectorExternalTextAsync(InspectorExternalTextWatch owner)
    {
        var observed = Volatile.Read(ref owner.Version);
        bool OwnsEditor() => ReferenceEquals(_inspectorExternalTextWatch, owner) &&
            ReferenceEquals(_inspectorEditCancellation, owner.EditOwner) && !owner.Token.IsCancellationRequested &&
            IsRightPanelOpen && IsFilesTab && IsInspectorTextEditing && !IsOrchestrationClosing &&
            CurrentProject is { IsRemote: false, IsArchived: false } && ComposerDraftVisit == owner.Visit &&
            _inspectorEditKey == owner.Key && CaptureInspectorEditKey() == owner.Key;
        try
        {
            if (!OwnsEditor()) return;
            // Accept only an event observed while clean. A user edit+undo in
            // the debounce window still invalidates this particular request.
            var revision = _inspectorTextInputRevision;
            if (!CanReloadInspectorText || HasInspectorTextSaveFailure) return;
            await Task.Delay(TimeSpan.FromMilliseconds(140), owner.Token);
            observed = Volatile.Read(ref owner.Version);
            if (!OwnsEditor() || !CanReloadInspectorText || HasInspectorTextSaveFailure ||
                _inspectorTextInputRevision != revision) return;
            await ReloadInspectorTextAsync(() => OwnsEditor() && !HasInspectorTextSaveFailure &&
                Volatile.Read(ref owner.Version) == observed);
        }
        catch (OperationCanceledException) when (owner.Token.IsCancellationRequested) { }
        finally
        {
            Interlocked.Exchange(ref owner.Queued, 0);
            if (OwnsEditor() && observed != Volatile.Read(ref owner.Version)) QueueInspectorExternalTextWatch(owner);
        }
    }

    private void StopInspectorExternalTextWatch()
    {
        var owner = _inspectorExternalTextWatch;
        _inspectorExternalTextWatch = null;
        owner?.Watcher.Dispose();
    }
}
