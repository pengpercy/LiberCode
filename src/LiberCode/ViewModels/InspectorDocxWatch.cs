using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class InspectorDocxSelection(InlineFileReference file, string root, string projectId, long visit,
        int request, ObservedDocxPreview source, string digest)
    {
        internal readonly InlineFileReference File = file;
        internal readonly string Root = root;
        internal readonly string ProjectId = projectId;
        internal readonly long Visit = visit;
        internal readonly int Request = request;
        internal readonly ObservedDocxPreview Source = source;
        internal string Digest = digest;
    }

    private sealed class InspectorDocxWatch(FileSystemWatcher watcher, InspectorDocxSelection selection)
    {
        internal readonly FileSystemWatcher Watcher = watcher;
        internal readonly InspectorDocxSelection Selection = selection;
        internal readonly CancellationTokenSource Lifetime = new();
        internal CancellationToken Token;
        internal int Version;
        internal int Queued;
    }

    private InspectorDocxSelection? _inspectorDocxSelection;
    private InspectorDocxWatch? _inspectorDocxWatch;
    private bool _isInspectorDocxPreviewStale;

    public bool IsInspectorDocxPreviewStale
    {
        get => _isInspectorDocxPreviewStale;
        private set => SetProperty(ref _isInspectorDocxPreviewStale, value);
    }

    private bool CanObserveInspectorDocx() => !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } && ObservedDocxPreview.IsSupported;

    private bool OwnsInspectorDocxSelection(InspectorDocxSelection selection) => CanObserveInspectorDocx() &&
        ReferenceEquals(ActiveInspectorFile, selection.File) && selection.ProjectId == CurrentProject?.Id &&
        selection.Root == InspectorWorkingDirectory && selection.Visit == ComposerDraftVisit &&
        selection.Request == _fileRequest;

    private void RefreshInspectorDocxWatch()
    {
        var selection = _inspectorDocxSelection;
        if (selection is null || !OwnsInspectorDocxSelection(selection) ||
            !IsRightPanelOpen || !IsFilesTab || !IsFileViewerVisible)
        {
            StopInspectorDocxWatch();
            return;
        }
        if (ReferenceEquals(_inspectorDocxWatch?.Selection, selection)) return;
        StopInspectorDocxWatch();
        var path = selection.Source.FilePath;
        if (Path.GetDirectoryName(path) is not { } folder) return;
        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                IncludeSubdirectories = false
            };
            var owner = new InspectorDocxWatch(watcher, selection);
            owner.Token = owner.Lifetime.Token;
            _inspectorDocxWatch = owner;
            void Changed(FileSystemEventArgs args)
            {
                if (!string.Equals(args.FullPath, path, StringComparison.Ordinal) &&
                    (args is not RenamedEventArgs rename ||
                     !string.Equals(rename.OldFullPath, path, StringComparison.Ordinal))) return;
                Interlocked.Increment(ref owner.Version);
                QueueInspectorDocxWatch(owner);
            }
            watcher.Changed += (_, args) => Changed(args);
            watcher.Created += (_, args) => Changed(args);
            watcher.Deleted += (_, args) => Changed(args);
            watcher.Renamed += (_, args) => Changed(args);
            watcher.Error += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_inspectorDocxWatch, owner)) StopInspectorDocxWatch();
            });
            watcher.EnableRaisingEvents = true;
            QueueInspectorDocxWatch(owner);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            StopInspectorDocxWatch();
        }
    }

    private void QueueInspectorDocxWatch(InspectorDocxWatch owner)
    {
        if (owner.Token.IsCancellationRequested || Interlocked.Exchange(ref owner.Queued, 1) != 0) return;
        Dispatcher.UIThread.Post(() => _ = ObserveInspectorDocxAsync(owner));
    }

    private async Task ObserveInspectorDocxAsync(InspectorDocxWatch owner)
    {
        var observed = Volatile.Read(ref owner.Version);
        var selected = owner.Selection;
        bool OwnsWatch() => ReferenceEquals(_inspectorDocxWatch, owner) &&
            ReferenceEquals(_inspectorDocxSelection, selected) && !owner.Token.IsCancellationRequested &&
            IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && OwnsInspectorDocxSelection(selected);
        try
        {
            if (!OwnsWatch()) return;
            await Task.Delay(TimeSpan.FromMilliseconds(140), owner.Token);
            observed = Volatile.Read(ref owner.Version);
            if (!OwnsWatch()) return;
            var digest = selected.Digest;
            using var read = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
            read.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var refresh = await Task.Run(async () =>
                {
                    var revision = await selected.Source.ReadChangedAsync(digest, read.Token);
                    var content = revision is ObservedDocxPreview.RevisionRead.Updated updated
                        ? ProjectDocxPreview(updated.Document) : null;
                    return (Revision: revision, Content: content);
                }, read.Token);
                if (!OwnsWatch() || read.IsCancellationRequested || Volatile.Read(ref owner.Version) != observed) return;
                IsInspectorDocxPreviewStale = refresh.Revision is ObservedDocxPreview.RevisionRead.Unavailable;
                if (refresh.Revision is not ObservedDocxPreview.RevisionRead.Updated updated ||
                    refresh.Content is not { } rendered) return;
                selected.Digest = updated.Digest;
                _liveFileText = rendered.Text;
                InspectorStyledDocument = rendered.Styled;
                InspectorDocxMedia = rendered.DocxMedia;
                OnPropertyChanged(nameof(InspectorFileText));
                OnPropertyChanged(nameof(InspectorFileLines));
            }
            catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        }
        catch (OperationCanceledException) when (owner.Token.IsCancellationRequested) { }
        finally
        {
            Interlocked.Exchange(ref owner.Queued, 0);
            if (OwnsWatch() && observed != Volatile.Read(ref owner.Version)) QueueInspectorDocxWatch(owner);
        }
    }

    private void StopInspectorDocxWatch()
    {
        var owner = _inspectorDocxWatch;
        _inspectorDocxWatch = null;
        if (owner is null) return;
        owner.Lifetime.Cancel();
        owner.Watcher.Dispose();
        owner.Lifetime.Dispose();
    }
}
