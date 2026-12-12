using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // This renderer is not virtualized. Never offer a partial preview as a writable file.
    internal bool CanPreviewInspectorMarkdown =>
        IsInspectorTextEditing && _inspectorEditSnapshot is not null && _inspectorEditKey is { } key &&
        (key.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
         key.Path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase)) &&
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
