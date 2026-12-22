using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record InspectorWorkbook(XlsxPreviewReader.Workbook Workbook, XlsxSheetPreview First, InlineFileReference File,
        string ProjectId, string Root, int Request, long Visit, string FirstText);

    private readonly SemaphoreSlim _inspectorSheetSlot = new(1, 1);
    private InspectorWorkbook? _inspectorWorkbook;
    private CancellationTokenSource? _inspectorSheetRead;
    private XlsxPreviewReader.SheetChoice? _selectedInspectorWorkbookSheet;
    private bool _updatingInspectorWorkbookChoices;
    private bool _inspectorWorkbookVisible;
    private XlsxSheetPreview? _currentInspectorGridSheet;
    private bool _inspectorXlsxGridVisible;

    public bool HasInspectorXlsxGrid => _inspectorWorkbook is { } owner &&
        IsMountedInspectorWorkbook(owner) && _currentInspectorGridSheet?.Navigation is not null;
    public bool IsInspectorXlsxGridVisible => _inspectorXlsxGridVisible && HasInspectorXlsxGrid;
    public XlsxSheetPreview? InspectorXlsxGridSheet => IsInspectorXlsxGridVisible ? _currentInspectorGridSheet : null;
    public string InspectorXlsxGridToggleLabel => UiText.T(IsInspectorXlsxGridVisible ? "文本" : "表格");

    [RelayCommand]
    private void ToggleInspectorXlsxGrid()
    {
        if (!HasInspectorXlsxGrid) return;
        _inspectorXlsxGridVisible = !IsInspectorXlsxGridVisible;
        NotifyInspectorXlsxGrid();
    }

    private void SetInspectorGridSheet(XlsxSheetPreview? sheet)
    {
        _currentInspectorGridSheet = sheet;
        _inspectorXlsxGridVisible = false;
        NotifyInspectorXlsxGrid();
    }

    private void NotifyInspectorXlsxGrid()
    {
        OnPropertyChanged(nameof(HasInspectorXlsxGrid));
        OnPropertyChanged(nameof(IsInspectorXlsxGridVisible));
        OnPropertyChanged(nameof(InspectorXlsxGridSheet));
        OnPropertyChanged(nameof(InspectorXlsxGridToggleLabel));
    }

    public bool HasInspectorWorkbookChoices => _inspectorWorkbookVisible;

    public IReadOnlyList<XlsxPreviewReader.SheetChoice> InspectorWorkbookChoices =>
        _inspectorWorkbookVisible && _inspectorWorkbook is { } owner ? owner.Workbook.Choices : [];

    public XlsxPreviewReader.SheetChoice? SelectedInspectorWorkbookSheet
    {
        get => _selectedInspectorWorkbookSheet;
        set
        {
            if (_updatingInspectorWorkbookChoices || value is null ||
                ReferenceEquals(value, _selectedInspectorWorkbookSheet) ||
                _inspectorWorkbook is not { } owner || !IsMountedInspectorWorkbook(owner) ||
                !owner.Workbook.Choices.Any(choice => ReferenceEquals(choice, value))) return;
            CancelInspectorSheetRead();
            SetInspectorGridSheet(null);
            _selectedInspectorWorkbookSheet = value;
            OnPropertyChanged(nameof(SelectedInspectorWorkbookSheet));
            if (ReferenceEquals(value, owner.Workbook.Choices[0]))
            {
                PublishWorkbookText(owner.FirstText);
                SetInspectorGridSheet(owner.First);
                return;
            }
            PublishWorkbookText(UiText.T("正在读取工作表…"));
            _ = ReadInspectorSheetAsync(owner, value);
        }
    }

    private bool OwnsInspectorWorkbook(InspectorWorkbook owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.ProjectId &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root;

    private bool IsMountedInspectorWorkbook(InspectorWorkbook owner) =>
        ReferenceEquals(_inspectorWorkbook, owner) && OwnsInspectorWorkbook(owner) &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing;

    private void InstallInspectorWorkbook(XlsxPreviewReader.Workbook workbook, XlsxSheetPreview first, InlineFileReference file,
        string projectId, string root, int request, long visit, string firstText)
    {
        var owner = new InspectorWorkbook(workbook, first, file, projectId, root, request, visit, firstText);
        if (!OwnsInspectorWorkbook(owner)) return;
        _inspectorWorkbook = owner;
        RefreshInspectorWorkbookScope();
    }

    private void ResetInspectorWorkbook()
    {
        _inspectorWorkbook = null;
        CancelInspectorSheetRead();
        SetInspectorGridSheet(null);
        SetInspectorWorkbookChoices(null);
    }

    private void RefreshInspectorWorkbookScope()
    {
        if (_inspectorWorkbook is not { } owner) return;
        if (!OwnsInspectorWorkbook(owner))
        {
            ResetInspectorWorkbook();
            return;
        }
        if (!IsMountedInspectorWorkbook(owner))
        {
            if (!_inspectorWorkbookVisible && _currentInspectorGridSheet is null && _inspectorSheetRead is null) return;
            CancelInspectorSheetRead();
            SetInspectorWorkbookChoices(null);
            SetInspectorGridSheet(null);
            // Retain only the original snapshot and first preview for a mount
            // of the same file; don't carry a sheet selection across visits.
            PublishWorkbookText(owner.FirstText);
        }
        else
        {
            if (!_inspectorWorkbookVisible && owner.Workbook.Choices.Count > 1)
                SetInspectorWorkbookChoices(owner.Workbook.Choices[0]);
            if (_currentInspectorGridSheet is null && _inspectorSheetRead is null &&
                (_selectedInspectorWorkbookSheet is null ||
                 ReferenceEquals(_selectedInspectorWorkbookSheet, owner.Workbook.Choices.FirstOrDefault())))
                SetInspectorGridSheet(owner.First);
            else NotifyInspectorXlsxGrid();
        }
    }

    private void SetInspectorWorkbookChoices(XlsxPreviewReader.SheetChoice? choice)
    {
        var wasVisible = _inspectorWorkbookVisible;
        _inspectorWorkbookVisible = choice is not null;
        _selectedInspectorWorkbookSheet = choice;
        if (!wasVisible && choice is null) return;
        _updatingInspectorWorkbookChoices = true;
        try
        {
            OnPropertyChanged(nameof(InspectorWorkbookChoices));
            OnPropertyChanged(nameof(SelectedInspectorWorkbookSheet));
            OnPropertyChanged(nameof(HasInspectorWorkbookChoices));
        }
        finally { _updatingInspectorWorkbookChoices = false; }
    }

    private void CancelInspectorSheetRead()
    {
        var previous = _inspectorSheetRead;
        _inspectorSheetRead = null;
        previous?.Cancel();
    }

    private async Task ReadInspectorSheetAsync(InspectorWorkbook owner, XlsxPreviewReader.SheetChoice choice)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _inspectorSheetRead = operation;
        operation.CancelAfter(TimeSpan.FromSeconds(4));
        var token = operation.Token;
        bool Current() => ReferenceEquals(_inspectorSheetRead, operation) &&
            ReferenceEquals(_selectedInspectorWorkbookSheet, choice) && IsMountedInspectorWorkbook(owner);
        try
        {
            await _inspectorSheetSlot.WaitAsync(token);
            (XlsxSheetPreview Sheet, string Text) result;
            try
            {
                result = await Task.Run(() =>
                {
                    var sheet = owner.Workbook.ReadSheet(choice, token);
                    return (sheet, RenderXlsxSheet(sheet));
                }, token);
            }
            finally { _inspectorSheetSlot.Release(); }
            if (Current() && !token.IsCancellationRequested)
            {
                PublishWorkbookText(result.Text);
                SetInspectorGridSheet(result.Sheet);
            }
            else if (Current()) PublishWorkbookText(UiText.T("无法预览此工作表。"));
        }
        catch (Exception error) when (error is InvalidDataException or OperationCanceledException or IOException)
        {
            if (Current()) PublishWorkbookText(UiText.T("无法预览此工作表。"));
        }
        finally
        {
            if (ReferenceEquals(_inspectorSheetRead, operation)) _inspectorSheetRead = null;
        }
    }

    private void PublishWorkbookText(string text)
    {
        _liveFileText = text;
        OnPropertyChanged(nameof(InspectorFileText));
        OnPropertyChanged(nameof(InspectorFileLines));
    }

    private static string RenderXlsxSheet(XlsxSheetPreview sheet) =>
        RenderWorkbookPreview([(sheet.Name, sheet.Rows, sheet.Truncated)], false, UiText.T("Excel Workbook"));
}
