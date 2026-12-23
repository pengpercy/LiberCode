using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record ArchiveRasterScope(LocalArchivePreview Archive, InlineFileReference File,
        string Project, string Root, int Request, long Visit);
    private sealed record ArchiveRasterImage(ArchiveRasterScope Scope, LocalArchiveEntry Entry, Bitmap Image);
    private ArchiveRasterScope? _archiveRasterScope;
    private ArchiveRasterImage? _archiveRasterImage;

    private bool OwnsArchiveRasterScope(ArchiveRasterScope scope) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == scope.Project &&
        scope.Request == _fileRequest && scope.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, scope.File) && InspectorWorkingDirectory == scope.Root &&
        ReferenceEquals(InspectorArchive, scope.Archive);

    private bool IsMountedArchiveRasterScope(ArchiveRasterScope scope) =>
        ReferenceEquals(_archiveRasterScope, scope) && OwnsArchiveRasterScope(scope) &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible;

    public Bitmap? InspectorArchiveEntryImage => _archiveRasterImage is { } owner &&
        IsMountedArchiveRasterScope(owner.Scope) && ReferenceEquals(SelectedInspectorArchiveEntry, owner.Entry)
        ? owner.Image : null;
    public bool HasInspectorArchiveEntryImage => InspectorArchiveEntryImage is not null;

    private void RetireInspectorArchiveImage()
    {
        if (_archiveRasterImage is not { } owner) return;
        _archiveRasterImage = null;
        Dispatcher.UIThread.Post(owner.Image.Dispose, DispatcherPriority.Background);
        NotifyInspectorArchiveImage();
    }

    private void ResetInspectorArchiveRasterScope()
    {
        var prior = _archiveRasterScope;
        _archiveRasterScope = null;
        RetireInspectorArchiveImage();
        if (_archiveRasterScope is null && prior is not null && ReferenceEquals(InspectorArchive, prior.Archive) &&
            SelectedInspectorArchiveEntry is { } entry && ArchiveMemberPngPreview.IsPngMember(entry))
        {
            SelectedInspectorArchiveRow = null;
            if (_archiveRasterScope is null && ReferenceEquals(SelectedInspectorArchiveEntry, entry)) SelectedInspectorArchiveEntry = null;
        }
    }

    private void RefreshInspectorArchiveRasterScope()
    {
        if (_archiveRasterScope is not { } scope) return;
        if (!OwnsArchiveRasterScope(scope)) { ResetInspectorArchiveRasterScope(); return; }
        if (!IsMountedArchiveRasterScope(scope) &&
            SelectedInspectorArchiveEntry is { } entry && ArchiveMemberPngPreview.IsPngMember(entry))
        {
            // A retired mounted image or in-flight raster must not reappear
            // when the panel returns. Preserve unrelated text selections.
            SelectedInspectorArchiveRow = null;
            if (ReferenceEquals(_archiveRasterScope, scope) && ReferenceEquals(SelectedInspectorArchiveEntry, entry))
                SelectedInspectorArchiveEntry = null;
        }
        NotifyInspectorArchiveImage();
    }

    private void NotifyInspectorArchiveImage()
    {
        OnPropertyChanged(nameof(InspectorArchiveEntryImage));
        OnPropertyChanged(nameof(HasInspectorArchiveEntryImage));
    }

    private static Bitmap? DecodeArchiveMemberPng(LocalArchiveEntry entry, ReadOnlyMemory<byte> data, CancellationToken token)
    {
        try
        {
            if (!ArchiveMemberPngPreview.TryPrepare(entry, data.Span, token, out var canonical) ||
                !MemoryMarshal.TryGetArray(canonical, out var bytes) || bytes.Array is not { } array) return null;
            // The canonical ordinary PNG is derived from the one CRC-checked
            // ReadEntry snapshot. No archive/path reopen or extraction.
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(array, bytes.Offset, bytes.Count, writable: false);
            var bitmap = NativeRasterPreview.Decode(stream, ArchiveMemberPngPreview.MaximumOutputDimension,
                ArchiveMemberPngPreview.MaximumPixels);
            if (bitmap.PixelSize.Width is <= 0 or > ArchiveMemberPngPreview.MaximumOutputDimension ||
                bitmap.PixelSize.Height is <= 0 or > ArchiveMemberPngPreview.MaximumOutputDimension)
            {
                bitmap.Dispose();
                return null;
            }
            return bitmap;
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or
            InvalidOperationException or NotSupportedException or OverflowException) { return null; }
    }
}
