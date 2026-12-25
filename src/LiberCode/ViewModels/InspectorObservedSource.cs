using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record ObservedSourceOwner(InlineFileReference File, InspectorEditKey Key,
        string Project, long Visit, int Request);

    private sealed class ObservedSourceWatch(FileSystemWatcher watcher, ObservedSourceOwner selection)
    {
        internal readonly FileSystemWatcher Watcher = watcher;
        internal readonly ObservedSourceOwner Selection = selection;
        internal readonly CancellationTokenSource Lifetime = new();
        internal CancellationToken Token;
        internal int Queued, Version;
    }

    private ObservedSourceOwner? _observedSourceOwner;
    private WorkspaceTextSnapshot? _observedSourceSnapshot;
    private ObservedSourceWatch? _observedSourceWatch;
    private (ObservedSourceOwner Owner, string Before, string After)? _publishingObservedSourceAppend;

    // This receipt exists only during the accepted append's display notification.
    // It conveys no filesystem authority and is not reusable for another refresh.
    internal bool IsPublishingObservedSourceAppend(InlineFileReference file, string before, string after) =>
        _publishingObservedSourceAppend is { } receipt && ReferenceEquals(receipt.Owner.File, file) &&
        ReferenceEquals(receipt.Before, before) && ReferenceEquals(receipt.After, after) &&
        ReferenceEquals(_observedSourceOwner, receipt.Owner) &&
        ReferenceEquals(InspectorSelectableSource, after) && OwnsObservedInspectorSource(receipt.Owner);

    private void CaptureObservedInspectorSource(InlineFileReference file, int request, ReviewSnapshot? review,
        bool isUtf8, bool utf8Bom, string? source)
    {
        if (!isUtf8 || string.IsNullOrEmpty(source) || review is null ||
            review.Version.Length is <= 0 or > 64 * 1024 ||
            PreviewFileFormat.Classify(file.FullPath) != PreviewFileKind.Text ||
            DelimitedPreviewReader.DelimiterFor(file.FullPath) is not null ||
            CaptureInspectorEditKey() is not { } key || CurrentProject?.Id is not { } project ||
            WorkspaceFilePreviewRoute.Resolve(file.FullPath, key.Root, [key.Root]) is not
                { Kind: WorkspaceFilePreviewKind.File, Path: { } full } ||
            !ProjectWorkspace.PathComparer.Equals(review.Version.Path, full) ||
            PreviewTextDecoder.SplitSourceLines(source).Length > 200) return;
        _observedSourceSnapshot = new(key.Root, full, review.Version.Identity, Convert.ToHexString(review.Digest), utf8Bom, source);
        _observedSourceOwner = new(file, key, project, ComposerDraftVisit, request);
        RefreshObservedInspectorSource();
    }

    private bool OwnsObservedInspectorSource(ObservedSourceOwner selection) =>
        ProjectContentSearch.IsSupported && !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        !_hostLifetime.IsCancellationRequested && IsRightPanelOpen && IsFilesTab && IsFileViewerVisible &&
        InspectorSourceViewportReady && !IsInspectorTextEditing && !IsSavingInspectorText &&
        _inspectorEditCancellation is null && !_inspectorEditDrafts.ContainsKey(selection.Key) &&
        _sourceLineReviewOwner is null && _rangeReview is null &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == selection.Project &&
        ReferenceEquals(ActiveInspectorFile, selection.File) && ComposerDraftVisit == selection.Visit &&
        _fileRequest == selection.Request && CaptureInspectorEditKey() == selection.Key;

    private void ResetObservedInspectorSource()
    {
        StopObservedInspectorSource();
        _observedSourceOwner = null;
        _observedSourceSnapshot = null;
    }

    private void RefreshObservedInspectorSource()
    {
        if (_observedSourceOwner is not { } selection || _observedSourceSnapshot is not { } snapshot ||
            !OwnsObservedInspectorSource(selection))
        {
            StopObservedInspectorSource();
            return;
        }
        if (ReferenceEquals(_observedSourceWatch?.Selection, selection)) return;
        StopObservedInspectorSource();
        if (Path.GetDirectoryName(snapshot.FilePath) is not { } directory) return;
        try
        {
            var watcher = new FileSystemWatcher(directory)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false
            };
            var owner = new ObservedSourceWatch(watcher, selection);
            owner.Token = owner.Lifetime.Token;
            _observedSourceWatch = owner;
            watcher.Changed += (_, args) =>
            {
                if (!string.Equals(args.FullPath, snapshot.FilePath, StringComparison.Ordinal)) return;
                Interlocked.Increment(ref owner.Version);
                QueueObservedInspectorSource(owner);
            };
            watcher.Error += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_observedSourceWatch, owner)) StopObservedInspectorSource();
            });
            watcher.EnableRaisingEvents = true;
            // Examine once after subscribing to cover the initial read/watcher gap.
            QueueObservedInspectorSource(owner);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            StopObservedInspectorSource();
        }
    }

    private void QueueObservedInspectorSource(ObservedSourceWatch owner)
    {
        if (owner.Token.IsCancellationRequested || Interlocked.Exchange(ref owner.Queued, 1) != 0) return;
        Dispatcher.UIThread.Post(() => _ = ReadObservedInspectorSourceAsync(owner));
    }

    private async Task ReadObservedInspectorSourceAsync(ObservedSourceWatch owner)
    {
        var observed = Volatile.Read(ref owner.Version);
        bool Current() => ReferenceEquals(_observedSourceWatch, owner) &&
            ReferenceEquals(_observedSourceOwner, owner.Selection) && !owner.Token.IsCancellationRequested &&
            OwnsObservedInspectorSource(owner.Selection);
        try
        {
            if (!Current()) return;
            await Task.Delay(TimeSpan.FromMilliseconds(140), owner.Token);
            observed = Volatile.Read(ref owner.Version);
            if (!Current() || _observedSourceSnapshot is not { } baseline ||
                !ReferenceEquals(InspectorSelectableSource, baseline.Text)) return;
            using var read = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
            read.CancelAfter(TimeSpan.FromSeconds(2));
            var next = await WorkspaceTextEdit.ReadObservedAsync(baseline, read.Token);
            if (next is null || next.Digest == baseline.Digest || !Current() ||
                await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(
                    next.FilePath, next.Root, [next.Root], read.Token) != baseline.Identity) return;
            if (!Current() || read.IsCancellationRequested || observed != Volatile.Read(ref owner.Version) ||
                !ReferenceEquals(_observedSourceSnapshot, baseline) || !ReferenceEquals(InspectorSelectableSource, baseline.Text) ||
                next.Identity != baseline.Identity ||
                next.Utf8Bom != baseline.Utf8Bom || next.Text.Length <= baseline.Text.Length ||
                !next.Text.StartsWith(baseline.Text, StringComparison.Ordinal) ||
                System.Text.Encoding.UTF8.GetByteCount(next.Text) + (next.Utf8Bom ? 3 : 0) > 64 * 1024 ||
                PreviewTextDecoder.SplitSourceLines(next.Text).Length > 200)
                return;

            // Keep the open reference and source viewport. Old digests cannot
            // authorize review of new bytes: reacquire by explicit file opening.
            _observedSourceSnapshot = next;
            _reviewSnapshot = null;
            NotifySourceLineReview();
            NotifySourceRangeReview();
            _liveFileText = FormatInspectorText(new(next.Text, false));
            InspectorSelectableSource = next.Text;
            OnPropertyChanged(nameof(InspectorFileText));
            _publishingObservedSourceAppend = (owner.Selection, baseline.Text, next.Text);
            try { OnPropertyChanged(nameof(InspectorFileLines)); }
            finally { _publishingObservedSourceAppend = null; }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Interlocked.Exchange(ref owner.Queued, 0);
            if (Current() && observed != Volatile.Read(ref owner.Version)) QueueObservedInspectorSource(owner);
        }
    }

    private void StopObservedInspectorSource()
    {
        var owner = _observedSourceWatch;
        _observedSourceWatch = null;
        if (owner is null) return;
        owner.Lifetime.Cancel();
        owner.Watcher.Dispose();
        owner.Lifetime.Dispose();
    }
}
