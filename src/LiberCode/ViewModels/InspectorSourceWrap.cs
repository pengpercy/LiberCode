namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Only presentation of an already-owned source snapshot. No new file read
    // or authority is granted by the wrapping mode.
    internal bool CanUseInspectorSourceWrap => !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        !IsViewingNativeAgent && CurrentProject is { IsRemote: false, IsArchived: false } &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && InspectorSourceViewportReady &&
        !IsInspectorTextEditing && !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen && InspectorSelectableSource is not null;
}
