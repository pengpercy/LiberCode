using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record InspectorSvgOwner(Bitmap Image, InlineFileReference File, string Project,
        string Root, int Request, long Visit, string Source);
    private InspectorSvgOwner? _inspectorSvgOwner;
    private bool _inspectorSvgSourceMode;

    private static bool IsInspectorSvgPath(string path) =>
        string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase);

    private bool OwnsInspectorSvg(InspectorSvgOwner owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.Project &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root &&
        ReferenceEquals(InspectorSelectableSource, owner.Source);

    private bool IsMountedInspectorSvg(InspectorSvgOwner owner) =>
        ReferenceEquals(_inspectorSvgOwner, owner) && OwnsInspectorSvg(owner) &&
        ReferenceEquals(InspectorImage, owner.Image) && IsRightPanelOpen && IsFilesTab && IsFileViewerVisible;

    private bool IsInspectorSvgSourceEditAllowed => _inspectorSvgOwner is not { } owner ||
        OwnsInspectorSvg(owner) && _inspectorSvgSourceMode;

    public bool HasInspectorSvgPreview => _inspectorSvgOwner is { } owner &&
        IsMountedInspectorSvg(owner) && !IsInspectorTextEditing;
    public bool CanToggleInspectorSvgPreview => HasInspectorSvgPreview &&
        _inspectorEditCancellation is null && !IsSavingInspectorText;
    private bool IsInspectorSvgImageVisible => HasInspectorSvgPreview && !_inspectorSvgSourceMode;
    public string InspectorSvgToggleLabel => UiText.T(IsInspectorSvgImageVisible ? "文本" : "图片");

    [RelayCommand]
    private void ToggleInspectorSvgPreview()
    {
        if (!CanToggleInspectorSvgPreview) return;
        _inspectorSvgSourceMode = !_inspectorSvgSourceMode;
        NotifyInspectorSvg();
    }

    private void InstallInspectorSvg(Bitmap image, InlineFileReference file, string project,
        string root, int request, long visit, string source)
    {
        var owner = new InspectorSvgOwner(image, file, project, root, request, visit, source);
        if (!OwnsInspectorSvg(owner) || _inspectorEditCancellation is not null || IsInspectorTextEditing ||
            InspectorImage is not null)
        {
            image.Dispose();
            return;
        }
        _inspectorSvgOwner = owner;
        _inspectorSvgSourceMode = false;
        InspectorImage = image;
        // The setter notifies synchronously. If it caused a reload, that
        // reload owns retirement, not this installer.
        if (!ReferenceEquals(_inspectorSvgOwner, owner)) return;
        RefreshInspectorSvgScope();
    }

    private void ResetInspectorSvg()
    {
        if (_inspectorSvgOwner is not { } owner) return;
        _inspectorSvgOwner = null;
        _inspectorSvgSourceMode = false;
        if (ReferenceEquals(InspectorImage, owner.Image))
        {
            InspectorImage = null;
            Dispatcher.UIThread.Post(owner.Image.Dispose, DispatcherPriority.Background);
        }
        NotifyInspectorSvg();
    }

    private void RefreshInspectorSvgScope()
    {
        if (_inspectorSvgOwner is not { } owner) return;
        if (!OwnsInspectorSvg(owner)) { ResetInspectorSvg(); return; }
        NotifyInspectorSvg();
    }

    private void NotifyInspectorSvg()
    {
        OnPropertyChanged(nameof(HasInspectorSvgPreview));
        OnPropertyChanged(nameof(CanToggleInspectorSvgPreview));
        OnPropertyChanged(nameof(InspectorSvgToggleLabel));
        OnPropertyChanged(nameof(HasMediaPreview));
        OnPropertyChanged(nameof(CanStartInspectorTextEdit));
    }
}
