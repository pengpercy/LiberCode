using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    public sealed record InspectorNotebookPlots(IReadOnlyList<SavedNotebookPlot> Plots, bool HasOmissions);
    private sealed record NotebookOwner(InspectorNotebookPlots Media, InlineFileReference File,
        string ProjectId, string Root, int Request, long Visit);
    private NotebookOwner? _inspectorNotebookOwner;

    public InspectorNotebookPlots? InspectorNotebookMedia =>
        _inspectorNotebookOwner is { } owner && OwnsInspectorNotebook(owner) &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing
            ? owner.Media : null;

    public bool HasInspectorNotebookMedia => InspectorNotebookMedia is not null;

    private bool OwnsInspectorNotebook(NotebookOwner owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.ProjectId &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root;

    private void InstallInspectorNotebook(SavedNotebookDocument document, InlineFileReference file,
        string projectId, string root, int request, long visit)
    {
        var owner = new NotebookOwner(new(document.Plots, document.HasOmittedPlots),
            file, projectId, root, request, visit);
        if (!OwnsInspectorNotebook(owner)) return;
        _inspectorNotebookOwner = owner;
        NotifyInspectorNotebook();
    }

    private void ResetInspectorNotebook()
    {
        if (_inspectorNotebookOwner is null) return;
        _inspectorNotebookOwner = null;
        NotifyInspectorNotebook();
    }

    private void RefreshInspectorNotebookScope()
    {
        if (_inspectorNotebookOwner is not { } owner) return;
        if (!OwnsInspectorNotebook(owner)) ResetInspectorNotebook();
        else NotifyInspectorNotebook();
    }

    private void NotifyInspectorNotebook()
    {
        OnPropertyChanged(nameof(InspectorNotebookMedia));
        OnPropertyChanged(nameof(HasInspectorNotebookMedia));
    }
}
