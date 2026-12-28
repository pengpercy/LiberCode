using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

internal sealed partial class WorkspaceCommandPalette
{
    private enum PaletteIntent { Command, NewIn, Files, AddProject }

    private PaletteIntent _intent;
    private long _modeVisit = 1;
    internal bool CommittedLocalProject { get; private set; }
    private bool _settingMode;
    private bool _fileChordDown;
    private MainWindowViewModel.PaletteFileSession? _files;
    private MainWindowViewModel.PaletteFileSession? _committedFiles;
    private WorkspacePaletteItem? _pressedItem;
    private IPointer? _pressedPointer;
    private ListBoxItem? _pressedRow;
    private InputElement? _pressedCaptureSource;
    private long _pressedVisit;
    private readonly ContentControl _modeContent = new() { IsVisible = false };
    private readonly Button _addProjectMode = new()
    {
        Name = "PaletteAddProjectMode", Classes = { "ghost" }, IsVisible = false
    };

    private void SwitchToFiles()
    {
        ChangeIntent(PaletteIntent.Files);
        _files = _workspace.CapturePaletteFiles();
        _heading.Text = UiText.T("文件");
        _query.PlaceholderText = UiText.T("搜索文件");
        AutomationProperties.SetName(_query, _query.PlaceholderText ?? "");
        _addProjectMode.IsVisible = true;
        UpdateFileRows();
        FocusModeControl(_query);
    }

    private void SwitchToAddProject()
    {
        if (_intent != PaletteIntent.Files || Composing) return;
        ChangeIntent(PaletteIntent.AddProject);
        _heading.Text = UiText.T("添加项目");
        _query.IsVisible = _items.IsVisible = _status.IsVisible = false;
        _modeContent.IsVisible = true;
        var local = new Button { Name = "PaletteLocalProject", Content = UiText.T("本地文件夹") };
        _modeContent.Content = local;
        var opening = _modeVisit;
        local.Click += (_, _) =>
        {
            if (_modeVisit != opening || !ReferenceEquals(_modeContent.Content, local)) return;
            ShowLocalProjectPath();
        };
        FocusModeControl(local);
    }

    private void ShowLocalProjectPath()
    {
        var visit = _modeVisit;
        var composerVisit = _workspace.ComposerDraftVisit;
        var context = _workspace.ComposerContextId;
        var input = new TextBox { Name = "PaletteLocalProjectPath", PlaceholderText = UiText.T("请输入文件夹路径。") };
        var submit = new Button { Name = "PaletteSubmitLocalProject", Content = UiText.T("添加项目") };
        var feedback = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var body = new StackPanel { Spacing = 8, Children = { input, submit, feedback } };
        AutomationProperties.SetName(input, UiText.T("文件夹路径"));
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        _modeContent.Content = body;

        bool PaneIsCurrent() => IsVisible && _modeVisit == visit && _intent == PaletteIntent.AddProject &&
            ReferenceEquals(_modeContent.Content, body);
        bool OwnerIsCurrent() => PaneIsCurrent() && Owner is MainWindow parent &&
            ReferenceEquals(parent.DataContext, _workspace) && _workspace.ComposerDraftVisit == composerVisit &&
            _workspace.ComposerContextId == context && !_workspace.IsOverlayOpen &&
            !_workspace.IsSettingsOpen && !_workspace.IsModelPickerOpen;

        submit.Click += async (_, _) =>
        {
            if (!OwnerIsCurrent() || !submit.IsEnabled ||
                input.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 })) return;
            var path = input.Text?.Trim() ?? "";
            if (!IsLocalProjectPath(path))
            {
                feedback.Text = UiText.T("请选择一个现有的本地文件夹。");
                input.Focus();
                return;
            }
            submit.IsEnabled = input.IsEnabled = false;
            try
            {
                var ownerRetired = false;
                bool StillOwnsRequest()
                {
                    if (!OwnerIsCurrent()) ownerRetired = true;
                    return !ownerRetired;
                }
                var error = await _workspace.AddLocalProjectAsync(path, StillOwnsRequest);
                if (!PaneIsCurrent() || ownerRetired) return;
                // An explicit successful action can change the originating visit;
                // a retired pane may neither close nor announce a replacement.
                if (error is null)
                {
                    CommittedLocalProject = true;
                    Close();
                }
                else if (OwnerIsCurrent()) feedback.Text = UiText.T(error);
            }
            catch (OperationCanceledException) { }
            finally
            {
                submit.IsEnabled = input.IsEnabled = PaneIsCurrent();
            }
        };
        FocusModeControl(input);
    }

    private static bool IsLocalProjectPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        if (OperatingSystem.IsWindows())
            return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
                path[2] is ('/' or '\\') && !path.AsSpan(3).Contains(':');
        return !path.StartsWith("//", StringComparison.Ordinal);
    }

    private void ChangeIntent(PaletteIntent next)
    {
        ++_modeVisit;
        _intent = next;
        _settingMode = true;
        try
        {
            ClearPointerIntent();
            if (_files is { } oldFiles) _workspace.RetirePaletteFiles(oldFiles);
            _files = null;
            _startChosenProject = null;
            _picker = null;
            _parents.Clear();
            _back.IsVisible = _addProjectMode.IsVisible = false;
            _messageSearch?.Cancel();
            _messageSearch = null;
            _items.SelectedIndex = -1;
            _items.ItemsSource = null;
            _displayQuery = new("");
            _renderedQuery = "";
            _status.Text = "";
            _query.Text = "";
            _modeContent.Content = null;
        }
        finally { _settingMode = false; }
    }

    private void FocusModeControl(Control control)
    {
        var visit = _modeVisit;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && visit == _modeVisit && control.IsEffectivelyVisible) control.Focus();
        }, DispatcherPriority.Input);
    }

    private void UpdateFileRows()
    {
        var session = _files;
        var visit = _modeVisit;
        var query = _renderedQuery = _query.Text ?? "";
        _displayQuery = new ThreadSearchQuery(query);
        _items.SelectedIndex = -1;
        _items.ItemsSource = session is null || !_displayQuery.IsPaletteQueryWithinLimit
            ? Array.Empty<WorkspacePaletteItem>() : session.Rows
            .Where(row => _displayQuery.ScorePaletteTerm(row.Label) >= 0 ||
                _displayQuery.ScorePaletteTerm(row.RelativePath) >= 0)
            .Take(100)
            .Select(row =>
            {
                bool CanRun() => visit == _modeVisit && _intent == PaletteIntent.Files &&
                    (ReferenceEquals(session, _files) || ReferenceEquals(session, _committedFiles)) &&
                    _renderedQuery == query && _workspace.CanOpenPaletteFile(session, row);
                return new WorkspacePaletteItem(row.Label, UiText.T("文件"), row.RelativePath, null,
                    () => { if (CanRun()) ExecuteCommittedFile(session, row); }, CanRun, Detail: row.RelativePath);
            }).ToArray();
        _items.SelectedIndex = -1;
        _status.Text = UiText.T(!_displayQuery.IsPaletteQueryWithinLimit ? "搜索词过长（最多 200 字符）。" :
            session is null ? "尚未加载当前项目的文件。" :
            _items.ItemCount == 0 ? "没有匹配的文件。" : "仅显示已加载的文件。");
    }

    private void ExecuteCommittedFile(MainWindowViewModel.PaletteFileSession session, MainWindowViewModel.PaletteFileRow row)
    {
        if (!ReferenceEquals(_committedFiles, session)) return;
        _committedFiles = null;
        _ = _workspace.OpenPaletteFileAsync(session, row);
    }

    internal void DiscardUnclaimedFileSelection()
    {
        if (_committedFiles is not { } session) return;
        _committedFiles = null;
        _workspace.RetirePaletteFiles(session);
    }

    private void TrackPointerIntent(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_items).Properties.IsLeftButtonPressed) return;
        ClearPointerIntent();
        var visual = e.Source as Visual;
        var row = visual as ListBoxItem ?? visual?.FindAncestorOfType<ListBoxItem>();
        if (row is not { DataContext: WorkspacePaletteItem item } || !_items.IsVisualAncestorOf(row))
        {
            PostCatalogRefresh();
            return;
        }
        _pressedItem = item;
        _pressedRow = row;
        _pressedPointer = e.Pointer;
        _pressedVisit = _modeVisit;
        _pressedCaptureSource = e.Pointer.Captured as InputElement ?? e.Source as InputElement ?? row;
        _pressedCaptureSource.PointerCaptureLost += RetirePointerCapture;
    }

    private void RetirePointerRelease(PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(_pressedPointer, e.Pointer) || e.InitialPressMouseButton != MouseButton.Left) return;
        ClearPointerIntent();
        PostCatalogRefresh();
    }

    private void RetirePointerCapture(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!ReferenceEquals(sender, _pressedCaptureSource) || !ReferenceEquals(e.Pointer, _pressedPointer)) return;
        ClearPointerIntent();
        PostCatalogRefresh();
    }

    private void ClearPointerIntent()
    {
        if (_pressedCaptureSource is { } source) source.PointerCaptureLost -= RetirePointerCapture;
        _pressedCaptureSource = null;
        _pressedItem = null;
        _pressedRow = null;
        _pressedPointer = null;
    }
}
