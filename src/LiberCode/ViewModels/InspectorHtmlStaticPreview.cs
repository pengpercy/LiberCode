using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record InspectorHtmlOwner(StaticHtmlDocument Document, InlineFileReference File,
        string Project, string Root, string Source, int Request, long Visit);
    private InspectorHtmlOwner? _inspectorHtmlOwner;

    public StaticHtmlDocument? InspectorHtmlDocument => _inspectorHtmlOwner is { } owner &&
        OwnsInspectorHtml(owner) && IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing
        ? owner.Document : null;
    public bool HasInspectorHtmlDocument => InspectorHtmlDocument is not null;

    private bool OwnsInspectorHtml(InspectorHtmlOwner owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.Project &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root &&
        ReferenceEquals(InspectorSelectableSource, owner.Source);

    private void InstallInspectorHtml(StaticHtmlDocument document, InlineFileReference file, string project,
        string root, string source, int request, long visit)
    {
        var owner = new InspectorHtmlOwner(document, file, project, root, source, request, visit);
        if (!OwnsInspectorHtml(owner)) return;
        _inspectorHtmlOwner = owner;
        RefreshInspectorHtmlScope();
    }

    private void ResetInspectorHtml()
    {
        _inspectorHtmlOwner = null;
        RefreshInspectorHtmlScope();
    }

    private void RefreshInspectorHtmlScope()
    {
        if (_inspectorHtmlOwner is { } owner && !OwnsInspectorHtml(owner)) _inspectorHtmlOwner = null;
        OnPropertyChanged(nameof(InspectorHtmlDocument));
        OnPropertyChanged(nameof(HasInspectorHtmlDocument));
    }
}
