using Avalonia.Media.Imaging;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private InspectorFileVersion? _largeMarkdownSource;
    private static bool IsInspectorMarkdownPath(string path) =>
        path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);

    internal bool CanPreviewLargeMarkdown => _largeMarkdownSource is { } source && !IsInspectorTextEditing &&
        !IsOrchestrationClosing && CaptureInspectorCopyScope() is { } scope &&
        ProjectWorkspace.PathComparer.Equals(scope.Path, source.Path);

    internal async Task<IReadOnlyList<ReadOnlyMarkdownPreview>?> ReadLargeMarkdownAsync(CancellationToken token)
    {
        if (!CanPreviewLargeMarkdown || _largeMarkdownSource is not { } source ||
            CaptureInspectorCopyScope() is not { } captured) return null;
        var sections = await Task.Run(async () =>
        {
            var bytes = await ReadVerifiedPreviewBytesAsync(captured.Path, captured.Checkout, captured.Roots,
                ReadOnlyMarkdownPreview.MaximumBytes, source, token);
            return bytes is null ? null : ReadOnlyMarkdownPreview.Decode(bytes, token);
        }, token);
        token.ThrowIfCancellationRequested();
        return ReferenceEquals(source, _largeMarkdownSource) && !IsOrchestrationClosing &&
            !IsInspectorTextEditing && OwnsInspectorSource(captured) ? sections : null;
    }

    // This renderer is not virtualized. Never offer a partial preview as a writable file.
    internal bool CanPreviewInspectorMarkdown =>
        IsInspectorTextEditing && _inspectorPendingRejoin is null && _inspectorEditSnapshot is not null && _inspectorEditKey is { } key &&
        IsInspectorMarkdownPath(key.Path) &&
        FitsEditableMarkdownPreview(InspectorTextDraft);

    private static bool FitsEditableMarkdownPreview(string text) =>
        text.Length <= 64 * 1024 && text.AsSpan().Count('\n') < 512 && text.AsSpan().Count('\r') < 512;

    internal Func<bool>? CaptureReadOnlyMarkdownCopyGuard()
    {
        if (!CanPreviewLargeMarkdown || _largeMarkdownSource is not { } source ||
            CaptureInspectorCopyScope() is not { } scope) return null;
        return () => !IsOrchestrationClosing && !IsInspectorTextEditing &&
            ReferenceEquals(source, _largeMarkdownSource) && OwnsInspectorSource(scope);
    }

    internal Func<string, CancellationToken, Task<Bitmap?>>? CaptureMarkdownImageReader()
    {
        if (!CanPreviewInspectorMarkdown || _inspectorEditSnapshot is not { } source ||
            _inspectorEditCancellation is not { } visit || CaptureInspectorCopyScope() is not { } scope ||
            _inspectorEditKey is not { } key || key != CaptureInspectorEditKey() ||
            Path.GetDirectoryName(source.FilePath) is not { } directory) return null;
        var revision = _inspectorTextInputRevision;

        bool Current() => visit == _inspectorEditCancellation && !visit.IsCancellationRequested &&
            revision == _inspectorTextInputRevision && ReferenceEquals(source, _inspectorEditSnapshot) &&
            key == CaptureInspectorEditKey() && CanPreviewInspectorMarkdown && OwnsInspectorSource(scope);

        return async (target, cancellation) =>
        {
            // A plain relative child only. Do not resolve URIs, expand home paths or probe a checkout fallback.
            if (target.Length is 0 or > 1024 || target.IndexOfAny([':', '\\', '%', '?', '#']) >= 0 ||
                Path.IsPathRooted(target) || target.Split('/').Any(part => part is "" or ".." or "~" ||
                    part.Equals(".git", StringComparison.OrdinalIgnoreCase)) ||
                WorkspaceFilePreviewRoute.Resolve(target, directory, [directory]) is not
                    { Kind: WorkspaceFilePreviewKind.File, Path: { } path } ||
                !LocalMediaPreviewSource.IsRasterCandidate(path) || !Current()) return null;

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(visit.Token, cancellation);
            var token = deadline.Token;
            var image = await Task.Run(async () =>
            {
                if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(source.FilePath, source.Root, [source.Root], token)
                    != source.Identity) return null;
                var raster = await LocalMediaPreviewSource.ReadAsync(path, [source.Root], token);
                return !token.IsCancellationRequested && raster.Bytes is { } bytes ? DecodeInspectorRaster(bytes) : null;
            }, token);
            if (!token.IsCancellationRequested && Current()) return image;
            image?.Dispose();
            return null;
        };
    }

    // An accepted save replaces the file atomically within this visit. A different
    // file discovered by an explicit Reload starts a new control lifetime instead.
    private long _taskFileGeneration;
    internal (CancellationToken Visit, long File)? InspectorTaskScope =>
        _inspectorEditCancellation is { IsCancellationRequested: false } visit &&
        CanPreviewInspectorMarkdown && IsFilesTab && !IsInspectorTextWriteLocked &&
        !IsSavingInspectorText && !IsOrchestrationClosing && CaptureInspectorEditKey() == _inspectorEditKey
            ? (visit.Token, _taskFileGeneration) : null;

    internal Func<int, bool, bool> CaptureInspectorTaskEdit()
    {
        var visit = _inspectorEditCancellation;
        var file = _taskFileGeneration;
        var revision = _inspectorTextInputRevision;
        return (row, done) =>
        {
            if (file != _taskFileGeneration || visit is null || visit != _inspectorEditCancellation || visit.IsCancellationRequested ||
                revision != _inspectorTextInputRevision || !CanPreviewInspectorMarkdown || IsInspectorTextWriteLocked ||
                !IsFilesTab || CaptureInspectorEditKey() != _inspectorEditKey ||
                TranscriptMarkdown.SetRenderedTask(InspectorTextDraft, row, done) is not { } edited)
                return false;

            // Same debounce, ownership, conflict handling and byte-checked save as source typing.
            InspectorTextDraft = edited;
            return true;
        };
    }
}
