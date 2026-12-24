using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Func<InlineFileReference, bool, bool>? CaptureInspectorFileTabReorder(InlineFileReference source)
    {
        if (!CanReorderInspectorFileTabs() || CurrentProject is not { } project ||
            OpenFiles.Count < 2 || !HasExactInspectorFileTabProjection()) return null;
        var from = IndexOfOwnedFileTab(source);
        if (from < 0) return null;

        var scope = CaptureOpenFileScope();
        var epoch = _fileTreeRevealViewEpoch;
        var files = OpenFiles.ToArray();
        var sourceTab = InspectorOpenFileTabs[from];
        var preview = _previewInspectorFile;
        return Move;

        bool Move(InlineFileReference target, bool after)
        {
            if (ReferenceEquals(source, target) || !CanReorderInspectorFileTabs() ||
                epoch != _fileTreeRevealViewEpoch || scope != CaptureOpenFileScope() ||
                !ReferenceEquals(project, CurrentProject) || !ReferenceEquals(preview, _previewInspectorFile) ||
                !OpenFiles.SequenceEqual(files, ReferenceEqualityComparer.Instance) ||
                !HasExactInspectorFileTabProjection() || !ReferenceEquals(InspectorOpenFileTabs[from], sourceTab))
                return false;

            var to = IndexOfOwnedFileTab(target);
            if (to < 0) return false;

            // Identify the insertion edge before removing the source. Removing
            // an earlier source shifts the target down by one.
            var insertion = to + (after ? 1 : 0) - (from < to ? 1 : 0);
            if (insertion == from) return false;

            // Only an actual reorder of this exact preview promotes it. Move
            // both existing objects rather than recreating a tab or reselecting
            // the active editor (which would reset its preview and draft).
            if (ReferenceEquals(_previewInspectorFile, source)) _previewInspectorFile = null;
            OpenFiles.Move(from, insertion);
            sourceTab.IsPreview = ReferenceEquals(_previewInspectorFile, source);
            InspectorOpenFileTabs.Move(from, insertion);
            return true;
        }
    }

    // Middle-click grants no new action: capture the exact already-owned
    // file-strip projection during press, then the view may use the existing
    // CloseFileCommand only if this same scope is still current on release.
    internal Func<bool>? CaptureInspectorFileTabMiddleClose(InlineFileReference source)
    {
        if (!CanReorderInspectorFileTabs() || IsViewingNativeAgent ||
            CurrentProject is not { } project || !HasExactInspectorFileTabProjection()) return null;
        var from = IndexOfOwnedFileTab(source);
        if (from < 0) return null;
        var scope = CaptureOpenFileScope();
        var epoch = _fileTreeRevealViewEpoch;
        var request = _inspectorOpenFileRequest;
        var files = OpenFiles.ToArray();
        var tab = InspectorOpenFileTabs[from];
        return () => CanReorderInspectorFileTabs() && !IsViewingNativeAgent &&
            epoch == _fileTreeRevealViewEpoch && request == _inspectorOpenFileRequest &&
            scope == CaptureOpenFileScope() && ReferenceEquals(project, CurrentProject) &&
            OpenFiles.SequenceEqual(files, ReferenceEqualityComparer.Instance) &&
            HasExactInspectorFileTabProjection() && ReferenceEquals(InspectorOpenFileTabs[from], tab) &&
            ReferenceEquals(tab.File, source);
    }

    private bool CanReorderInspectorFileTabs() => OwnsInspectorFileTabs() &&
        !IsStaticPreview && !IsImportedPreview && !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen &&
        CurrentProject is { IsRemote: false, IsArchived: false };

    private bool HasExactInspectorFileTabProjection()
    {
        if (OpenFiles.Count != InspectorOpenFileTabs.Count) return false;
        for (var i = 0; i < OpenFiles.Count; i++)
            if (!ReferenceEquals(OpenFiles[i], InspectorOpenFileTabs[i].File)) return false;
        return true;
    }
}
