using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    public sealed record InspectorOdtMediaPreview(IReadOnlyList<DocxEmbeddedPngPreview> Images, bool HasOmissions)
    {
        public bool HasImages => Images.Count != 0;
    }

    private sealed record OdtOwner(InspectorOdtMediaPreview Media, InlineFileReference File,
        string ProjectId, string Root, int Request, long Visit);
    private OdtOwner? _inspectorOdtOwner;

    public InspectorOdtMediaPreview? InspectorOdtMedia =>
        _inspectorOdtOwner is { } owner && OwnsInspectorOdt(owner) &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing
            ? owner.Media : null;
    public bool HasInspectorOdtMedia => InspectorOdtMedia is not null;

    private bool OwnsInspectorOdt(OdtOwner owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.ProjectId &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root;

    private void InstallInspectorOdt(OdtDocumentPreview document, InlineFileReference file,
        string projectId, string root, int request, long visit)
    {
        var owner = new OdtOwner(new(document.Images, document.HasOmittedImages),
            file, projectId, root, request, visit);
        if (!OwnsInspectorOdt(owner)) return;
        _inspectorOdtOwner = owner;
        NotifyInspectorOdt();
    }

    private void ResetInspectorOdt()
    {
        if (_inspectorOdtOwner is null) return;
        _inspectorOdtOwner = null;
        NotifyInspectorOdt();
    }

    private void RefreshInspectorOdtScope()
    {
        if (_inspectorOdtOwner is not { } owner) return;
        if (!OwnsInspectorOdt(owner)) ResetInspectorOdt();
        else NotifyInspectorOdt();
    }

    private void NotifyInspectorOdt()
    {
        OnPropertyChanged(nameof(InspectorOdtMedia));
        OnPropertyChanged(nameof(HasInspectorOdtMedia));
    }
}
