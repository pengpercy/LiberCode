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
        IsInspectorTextEditing && _inspectorEditSnapshot is not null && _inspectorEditKey is { } key &&
        IsInspectorMarkdownPath(key.Path) &&
        InspectorTextDraft.Length <= 64 * 1024 && InspectorTextDraft.AsSpan().Count('\n') < 512 &&
        InspectorTextDraft.AsSpan().Count('\r') < 512;

    internal Func<int, bool, bool> CaptureInspectorTaskEdit()
    {
        var visit = _inspectorEditCancellation;
        var revision = _inspectorTextInputRevision;
        return (row, done) =>
        {
            if (visit is null || visit != _inspectorEditCancellation || visit.IsCancellationRequested ||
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
