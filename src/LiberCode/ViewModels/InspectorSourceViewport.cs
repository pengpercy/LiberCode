using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record FileViewportKey(string? Thread, string Project, string Checkout, string File);
    internal sealed record InspectorSourceRevealRequest(int Sequence, long Visit, long ViewEpoch,
        FileViewportKey Key, InlineFileReference File);

    private InspectorSourceRevealRequest? _inspectorSourceReveal;

    internal InspectorSourceRevealRequest? InspectorSourceReveal =>
        _inspectorSourceReveal is { } reveal && reveal.Sequence == _inspectorOpenFileRequest &&
        reveal.Visit == ComposerDraftVisit && reveal.ViewEpoch == _fileTreeRevealViewEpoch &&
        CaptureSourceRevealKey(reveal.File) is { } key && SameSourceViewport(reveal.Key, key)
            ? reveal : null;

    private FileViewportKey? CaptureSourceRevealKey(InlineFileReference file) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing && IsRightPanelOpen &&
        IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing && ReferenceEquals(ActiveInspectorFile, file) &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        InspectorViewportCheckout is { Length: > 0 } checkout
            ? new(ActiveThread?.ThreadId, project.Id, checkout, file.FullPath) : null;

    private void PublishInspectorSourceReveal(int sequence, InlineFileReference file)
    {
        if (sequence != _inspectorOpenFileRequest || CaptureSourceRevealKey(file) is not { } key) return;
        _inspectorSourceReveal = new(sequence, ComposerDraftVisit, _fileTreeRevealViewEpoch, key, file);
        OnPropertyChanged(nameof(InspectorSourceReveal));
    }

    private sealed class FileViewportKeyComparer : IEqualityComparer<FileViewportKey>
    {
        public bool Equals(FileViewportKey? left, FileViewportKey? right) => left is not null && right is not null &&
            left.Thread == right.Thread && left.Project == right.Project &&
            ProjectWorkspace.PathComparer.Equals(left.Checkout, right.Checkout) &&
            ProjectWorkspace.PathComparer.Equals(left.File, right.File);

        public int GetHashCode(FileViewportKey key) => HashCode.Combine(key.Thread, key.Project,
            ProjectWorkspace.PathComparer.GetHashCode(key.Checkout), ProjectWorkspace.PathComparer.GetHashCode(key.File));
    }

    private static readonly FileViewportKeyComparer FileViewportKeys = new();
    internal static bool SameSourceViewport(FileViewportKey? left, FileViewportKey right) => FileViewportKeys.Equals(left, right);
    private readonly Dictionary<FileViewportKey, double> _sourceViewportOffsets = new(FileViewportKeys);

    internal double GetSourceViewport(FileViewportKey key) => _sourceViewportOffsets.GetValueOrDefault(key);

    internal void SetSourceViewport(FileViewportKey key, double offset)
    {
        if (!double.IsFinite(offset) || offset < 0) return;
        if (!_sourceViewportOffsets.ContainsKey(key) && _sourceViewportOffsets.Count >= 128)
            _sourceViewportOffsets.Remove(_sourceViewportOffsets.Keys.First());
        _sourceViewportOffsets[key] = offset;
    }
}
