using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static (string Text, string Summary, XlsxSheetPreview? Grid) FormatDelimitedInspectorText(InspectorTextSnapshot preview, char delimiter)
    {
        var result = DelimitedPreviewReader.Parse(preview.Text.AsSpan(), delimiter, inputComplete: !preview.Truncated);
        static string ReadableCell(string value) => value.ReplaceLineEndings(" ↵ ").Replace('\t', ' ');
        var rows = result.Rows.Select(row => string.Join('\t', row.Select(ReadableCell)));
        var body = FormatInspectorText(new(string.Join('\n', rows), result.Truncated));
        var culture = UiText.UsageNumberCulture;
        var size = PreviewByteSize.Format(preview.Bytes, culture);
        var label = result.Truncated ? "{0:N0} 行 · {1:N0} 列 · {2}（部分）" : "{0:N0} 行 · {1:N0} 列 · {2}";
        return (body, string.Format(culture, UiText.T(label), result.DataRowCount, result.ColumnCount, size), result.CreateReadOnlyGrid());
    }

    private sealed record InspectorDelimitedOwner(XlsxSheetPreview Grid, InlineFileReference File,
        string ProjectId, string Root, int Request, long Visit);

    private InspectorDelimitedOwner? _inspectorDelimitedOwner;
    private bool _inspectorDelimitedGridVisible;

    private bool OwnsInspectorDelimited(InspectorDelimitedOwner owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.ProjectId &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root;

    private bool IsMountedInspectorDelimited(InspectorDelimitedOwner owner) =>
        ReferenceEquals(_inspectorDelimitedOwner, owner) && OwnsInspectorDelimited(owner) &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing;

    public bool HasInspectorDelimitedGrid => _inspectorDelimitedOwner is { } owner &&
        IsMountedInspectorDelimited(owner);
    public bool IsInspectorDelimitedGridVisible => _inspectorDelimitedGridVisible && HasInspectorDelimitedGrid;
    public XlsxSheetPreview? InspectorDelimitedGridSheet => IsInspectorDelimitedGridVisible ? _inspectorDelimitedOwner?.Grid : null;
    public string InspectorDelimitedGridToggleLabel => UiText.T(IsInspectorDelimitedGridVisible ? "文本" : "表格");

    [RelayCommand]
    private void ToggleInspectorDelimitedGrid()
    {
        if (!HasInspectorDelimitedGrid) return;
        _inspectorDelimitedGridVisible = !IsInspectorDelimitedGridVisible;
        NotifyInspectorDelimitedGrid();
    }

    private void InstallInspectorDelimitedGrid(XlsxSheetPreview grid, InlineFileReference file,
        string projectId, string root, int request, long visit)
    {
        var owner = new InspectorDelimitedOwner(grid, file, projectId, root, request, visit);
        if (!OwnsInspectorDelimited(owner)) return;
        _inspectorDelimitedOwner = owner;
        _inspectorDelimitedGridVisible = false;
        NotifyInspectorDelimitedGrid();
    }

    private void ResetInspectorDelimitedGrid()
    {
        if (_inspectorDelimitedOwner is null && !_inspectorDelimitedGridVisible) return;
        _inspectorDelimitedOwner = null;
        _inspectorDelimitedGridVisible = false;
        NotifyInspectorDelimitedGrid();
    }

    private void RefreshInspectorDelimitedGridScope()
    {
        if (_inspectorDelimitedOwner is not { } owner) return;
        if (!OwnsInspectorDelimited(owner)) { ResetInspectorDelimitedGrid(); return; }
        if (!IsMountedInspectorDelimited(owner)) _inspectorDelimitedGridVisible = false;
        NotifyInspectorDelimitedGrid();
    }

    private void NotifyInspectorDelimitedGrid()
    {
        OnPropertyChanged(nameof(HasInspectorDelimitedGrid));
        OnPropertyChanged(nameof(IsInspectorDelimitedGridVisible));
        OnPropertyChanged(nameof(InspectorDelimitedGridSheet));
        OnPropertyChanged(nameof(InspectorDelimitedGridToggleLabel));
    }
}
