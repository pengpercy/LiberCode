namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Presentation only, on the existing complete local unified frame.
    // Never request a patch, full version, provider, or additional file read.
    internal bool CanUseInspectorDiffWrap => !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        !IsViewingNativeAgent && !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen &&
        CurrentProject is { IsRemote: false, IsArchived: false } && IsRightPanelOpen && ShowsWorkspaceDiff &&
        InspectorHunks is null && CurrentDiffReadingMemoryScope is not null && CurrentDiffReadingMemoryFrame is not null;

    internal bool CanUseInspectorDiffWrapFile(DiffFileGroupViewModel file) =>
        CanUseInspectorDiffWrap && OwnsDiffContent(file) && file.Status == "M" && !file.IsBinary &&
        file.FullVersions is null && !file.IsReadingFullVersions &&
        file.ReviewEntry is { PathIsWorkingDirectoryRelative: false, IsGitLink: false,
            OmitsDisplayedLines: false, LineCountsUnavailable: false } && file.Lines.Count > 0;
}
