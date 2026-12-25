using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record InspectorWorkbook(XlsxPreviewReader.Workbook Workbook, XlsxSheetPreview First, InlineFileReference File,
        string ProjectId, string Root, int Request, long Visit, string FirstText);

    private sealed record OdsGridChoice(string Name, XlsxSheetPreview Sheet)
    {
        public override string ToString() => Name;
    }

    private sealed record InspectorOdsWorkbook(IReadOnlyList<OdsGridChoice> Choices, InlineFileReference File,
        string ProjectId, string Root, int Request, long Visit);

    private InspectorOdsWorkbook? _inspectorOdsWorkbook;
    private readonly SemaphoreSlim _inspectorSheetSlot = new(1, 1);
    private InspectorWorkbook? _inspectorWorkbook;
    private CancellationTokenSource? _inspectorSheetRead;
    private object? _selectedInspectorWorkbookSheet;
    private bool _updatingInspectorWorkbookChoices;
    private bool _inspectorWorkbookVisible;
    private XlsxSheetPreview? _currentInspectorGridSheet;
    private bool _inspectorXlsxGridVisible;
    private bool _inspectorSheetGridRequested;
    private long _inspectorSheetSelectionVersion;

    public bool HasInspectorXlsxGrid => _currentInspectorGridSheet?.Navigation is not null &&
        (_inspectorWorkbook is { } owner && IsMountedInspectorWorkbook(owner) ||
         _inspectorOdsWorkbook is { } ods && IsMountedInspectorOdsWorkbook(ods));
    public bool IsInspectorXlsxGridVisible => _inspectorXlsxGridVisible && HasInspectorXlsxGrid;
    public XlsxSheetPreview? InspectorXlsxGridSheet => IsInspectorXlsxGridVisible ? _currentInspectorGridSheet : null;
    public bool AllowInspectorXlsxRangeCopy => _inspectorWorkbook is { } workbook &&
        IsMountedInspectorWorkbook(workbook) && IsInspectorXlsxGridVisible &&
        _currentInspectorGridSheet is { Truncated: false, Navigation: not null };
    internal object? CaptureInspectorXlsxRangeOwner(XlsxSheetPreview sheet) =>
        AllowInspectorXlsxRangeCopy && ReferenceEquals(_currentInspectorGridSheet, sheet) ? _inspectorWorkbook : null;
    public bool AllowInspectorOdsWholeSheetCopy => _inspectorOdsWorkbook is { } ods &&
        IsMountedInspectorOdsWorkbook(ods) && IsInspectorXlsxGridVisible &&
        _currentInspectorGridSheet is { Truncated: false, Navigation: not null } sheet &&
        ods.Choices.Any(choice => ReferenceEquals(choice.Sheet, sheet));
    private object _odsWholeSheetOwnerToken = new();
    public object? InspectorOdsWholeSheetOwnerToken => AllowInspectorOdsWholeSheetCopy ? _odsWholeSheetOwnerToken : null;
    internal object? CaptureInspectorOdsWholeSheetOwner(XlsxSheetPreview sheet) =>
        ReferenceEquals(_currentInspectorGridSheet, sheet) ? InspectorOdsWholeSheetOwnerToken : null;
    private void RetireInspectorOdsWholeSheetOwner() => _odsWholeSheetOwnerToken = new();
    public string InspectorXlsxGridToggleLabel => UiText.T(IsInspectorXlsxGridVisible ? "文本" : "表格");

    [RelayCommand]
    private void ToggleInspectorXlsxGrid()
    {
        if (!HasInspectorXlsxGrid) return;
        _inspectorXlsxGridVisible = !IsInspectorXlsxGridVisible;
        if (_inspectorOdsWorkbook is { } ods && IsMountedInspectorOdsWorkbook(ods))
        {
            // ODS text mode remains the complete original cached text. The
            // worksheet chooser belongs only to the grid and starts fresh.
            RetireInspectorOdsWholeSheetOwner();
            _currentInspectorGridSheet = ods.Choices[0].Sheet;
            SetInspectorWorkbookChoices(_inspectorXlsxGridVisible && ods.Choices.Count > 1 ? ods.Choices[0] : null);
        }
        NotifyInspectorXlsxGrid();
    }

    private void SetInspectorGridSheet(XlsxSheetPreview? sheet, bool showGrid = false)
    {
        RetireInspectorOdsWholeSheetOwner();
        _currentInspectorGridSheet = sheet;
        _inspectorXlsxGridVisible = showGrid && sheet?.Navigation is not null;
        NotifyInspectorXlsxGrid();
    }

    private void NotifyInspectorXlsxGrid()
    {
        OnPropertyChanged(nameof(HasInspectorXlsxGrid));
        OnPropertyChanged(nameof(IsInspectorXlsxGridVisible));
        OnPropertyChanged(nameof(InspectorXlsxGridSheet));
        OnPropertyChanged(nameof(AllowInspectorXlsxRangeCopy));
        OnPropertyChanged(nameof(AllowInspectorOdsWholeSheetCopy));
        OnPropertyChanged(nameof(InspectorOdsWholeSheetOwnerToken));
        OnPropertyChanged(nameof(InspectorXlsxGridToggleLabel));
    }

    public bool HasInspectorWorkbookChoices => _inspectorWorkbookVisible;

    public IReadOnlyList<object> InspectorWorkbookChoices => !_inspectorWorkbookVisible ? [] :
        _inspectorWorkbook is { } owner ? owner.Workbook.Choices :
        _inspectorOdsWorkbook is { } ods && IsMountedInspectorOdsWorkbook(ods) && IsInspectorXlsxGridVisible
            ? ods.Choices : [];

    public object? SelectedInspectorWorkbookSheet
    {
        get => _selectedInspectorWorkbookSheet;
        set
        {
            if (_updatingInspectorWorkbookChoices || value is null ||
                ReferenceEquals(value, _selectedInspectorWorkbookSheet)) return;
            if (value is OdsGridChoice odsChoice)
            {
                if (_inspectorOdsWorkbook is not { } ods || !IsMountedInspectorOdsWorkbook(ods) ||
                    !IsInspectorXlsxGridVisible || !_inspectorWorkbookVisible ||
                    !ods.Choices.Any(choice => ReferenceEquals(choice, odsChoice))) return;
                RetireInspectorOdsWholeSheetOwner();
                _selectedInspectorWorkbookSheet = odsChoice;
                _currentInspectorGridSheet = odsChoice.Sheet;
                OnPropertyChanged(nameof(SelectedInspectorWorkbookSheet));
                NotifyInspectorXlsxGrid();
                return;
            }
            if (value is not XlsxPreviewReader.SheetChoice xlsxChoice ||
                _inspectorWorkbook is not { } owner || !IsMountedInspectorWorkbook(owner) ||
                !owner.Workbook.Choices.Any(choice => ReferenceEquals(choice, xlsxChoice))) return;
            // Carry the confirmed presentation intent across a pending selection,
            // never the previous worksheet or its selected cells.
            var showGrid = IsInspectorXlsxGridVisible || _inspectorSheetGridRequested;
            var selectionVersion = CancelInspectorSheetRead();
            if (selectionVersion != _inspectorSheetSelectionVersion || !IsMountedInspectorWorkbook(owner)) return;
            _inspectorSheetGridRequested = showGrid;
            _selectedInspectorWorkbookSheet = value;
            bool CurrentSelection() => selectionVersion == _inspectorSheetSelectionVersion &&
                ReferenceEquals(_selectedInspectorWorkbookSheet, value) && IsMountedInspectorWorkbook(owner);
            SetInspectorGridSheet(null);
            if (!CurrentSelection()) return;
            OnPropertyChanged(nameof(SelectedInspectorWorkbookSheet));
            if (!CurrentSelection()) return;
            if (ReferenceEquals(value, owner.Workbook.Choices[0]))
            {
                PublishWorkbookText(owner.FirstText);
                if (CurrentSelection())
                {
                    _inspectorSheetGridRequested = false;
                    SetInspectorGridSheet(owner.First, showGrid);
                }
                return;
            }
            PublishWorkbookText(UiText.T("正在读取工作表…"));
            if (CurrentSelection()) _ = ReadInspectorSheetAsync(owner, xlsxChoice, showGrid);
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

    private bool OwnsInspectorOdsWorkbook(InspectorOdsWorkbook owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.ProjectId &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root;

    private bool IsMountedInspectorOdsWorkbook(InspectorOdsWorkbook owner) =>
        ReferenceEquals(_inspectorOdsWorkbook, owner) && OwnsInspectorOdsWorkbook(owner) &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing;

    private void InstallInspectorOdsWorkbook(OdsWorkbookPreview workbook, InlineFileReference file,
        string projectId, string root, int request, long visit)
    {
        if (workbook.GridSheets.Count == 0) return;
        var choices = workbook.GridSheets.Select(sheet => new OdsGridChoice(sheet.Name, sheet)).ToArray();
        var owner = new InspectorOdsWorkbook(choices, file, projectId, root, request, visit);
        if (!OwnsInspectorOdsWorkbook(owner)) return;
        _inspectorOdsWorkbook = owner;
        RefreshInspectorWorkbookScope();
    }

    private void ResetInspectorWorkbook()
    {
        _inspectorWorkbook = null;
        _inspectorOdsWorkbook = null;
        CancelInspectorSheetRead();
        SetInspectorGridSheet(null);
        SetInspectorWorkbookChoices(null);
    }

    private void RefreshInspectorWorkbookScope()
    {
        RefreshInspectorNotebookScope();
        RefreshInspectorOdtScope();
        RefreshInspectorDelimitedGridScope();
        if (_inspectorOdsWorkbook is { } ods)
        {
            if (!OwnsInspectorOdsWorkbook(ods))
            {
                ResetInspectorWorkbook();
                return;
            }
            if (!IsMountedInspectorOdsWorkbook(ods))
            {
                SetInspectorWorkbookChoices(null);
                SetInspectorGridSheet(null);
            }
            else if (_currentInspectorGridSheet is null)
                SetInspectorGridSheet(ods.Choices[0].Sheet);
            else NotifyInspectorXlsxGrid();
            return;
        }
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

    private void SetInspectorWorkbookChoices(object? choice)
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

    private long CancelInspectorSheetRead()
    {
        var selectionVersion = ++_inspectorSheetSelectionVersion;
        var previous = _inspectorSheetRead;
        _inspectorSheetRead = null;
        _inspectorSheetGridRequested = false;
        previous?.Cancel();
        return selectionVersion;
    }

    private async Task ReadInspectorSheetAsync(InspectorWorkbook owner, XlsxPreviewReader.SheetChoice choice, bool showGrid)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _inspectorSheetRead = operation;
        _inspectorSheetGridRequested = showGrid;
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
                if (result.Sheet.Navigation is null) _inspectorSheetGridRequested = false;
                PublishWorkbookText(result.Text);
                if (Current() && !token.IsCancellationRequested) SetInspectorGridSheet(result.Sheet, showGrid);
                else if (Current()) PublishFailure();
            }
            else if (Current()) PublishFailure();
        }
        catch (Exception error) when (error is InvalidDataException or OperationCanceledException or IOException)
        {
            if (Current()) PublishFailure();
        }
        finally
        {
            if (ReferenceEquals(_inspectorSheetRead, operation))
            {
                _inspectorSheetRead = null;
                _inspectorSheetGridRequested = false;
            }
        }

        void PublishFailure()
        {
            _inspectorSheetGridRequested = false;
            PublishWorkbookText(UiText.T("无法预览此工作表。"));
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
