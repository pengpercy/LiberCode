using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record FileTreePathHint(Button Row, FileTreeNode Node, MainWindowViewModel Workspace,
        Window Window, long Visit);
    private FileTreePathHint? _fileTreePathHint;
    private IDisposable? _fileTreePathHintDelay;

    private void WireFileTreePathHints()
    {
        FileTreePathHintScroll.ScrollChanged += (_, _) => CloseFileTreePathHint();
        FileTreePathHintBody.PointerEntered += (_, _) => CancelFileTreePathHintDelay();
        FileTreePathHintBody.PointerExited += (_, _) => ScheduleFileTreePathHintClose();
        FileTreeSelectablePath.AddHandler(PointerPressedEvent, (_, input) =>
        {
            if (_fileTreePathHint is not { } hint || !OwnsFileTreePathHint(hint) || input.Pointer.Type != PointerType.Mouse ||
                input.ClickCount != 3 || input.GetCurrentPoint(FileTreeSelectablePath).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            FileTreeSelectablePath.Focus();
            FileTreeSelectablePath.SelectAll();
            input.Handled = true;
        }, RoutingStrategies.Tunnel);
        FileTreeSelectablePath.KeyDown += (_, input) =>
        {
            if (input.Handled || input.Key != Key.Escape || input.KeyModifiers != KeyModifiers.None ||
                _fileTreePathHint is not { } hint || !FileTreeSelectablePath.IsFocused) return;
            var restore = OwnsFileTreePathHint(hint);
            CloseFileTreePathHint();
            if (restore) hint.Row.Focus();
            input.Handled = true;
        };
    }

    private void WireFileTreePathHintRow(Button row)
    {
        row.PointerEntered += (_, args) =>
        {
            if (args.Pointer.Type != PointerType.Mouse || row.DataContext is not FileTreeNode { IsNameSearchResult: true } node ||
                _workspace is not { } workspace || TopLevel.GetTopLevel(row) is not Window window) return;
            if (_fileTreePathHint is { } current && ReferenceEquals(current.Row, row) &&
                ReferenceEquals(current.Node, node) && OwnsFileTreePathHint(current) && FileTreePathHintPopup.IsOpen)
            {
                CancelFileTreePathHintDelay();
                return;
            }
            CloseFileTreePathHint();
            var hint = new FileTreePathHint(row, node, workspace, window, workspace.ComposerDraftVisit);
            if (!OwnsFileTreePathHint(hint) || node.FullPath.Length is 0 or > 4096 || node.FullPath.Any(char.IsControl)) return;
            _fileTreePathHint = hint;
            window.Deactivated += RetireFileTreePathHint;
            _fileTreePathHintDelay = DispatcherTimer.RunOnce(() =>
            {
                if (!ReferenceEquals(_fileTreePathHint, hint) || !OwnsFileTreePathHint(hint) || !row.IsPointerOver)
                {
                    if (ReferenceEquals(_fileTreePathHint, hint)) CloseFileTreePathHint();
                    return;
                }
                var full = node.FullPath;
                var relative = node.SearchDisplayPath.Replace('/', Path.DirectorySeparatorChar);
                var offset = full.EndsWith(relative, StringComparison.Ordinal) ? full.Length - relative.Length : -1;
                var projected = new FileTreeMatchText { Value = full, MatchIndices = offset >= 0
                    ? node.PathMatchIndices.Select(index => offset + index).ToArray() : [] };
                var runs = new InlineCollection();
                foreach (var fragment in projected.Inlines!.OfType<Run>())
                    runs.Add(new Run(fragment.Text ?? "") { FontWeight = fragment.FontWeight });
                FileTreeSelectablePath.Inlines = runs;
                FileTreePathHintPopup.PlacementTarget = row;
                FileTreePathHintPopup.IsOpen = true;
            }, TimeSpan.FromMilliseconds(450));
        };
        row.PointerExited += (_, _) =>
        {
            if (!ReferenceEquals(_fileTreePathHint?.Row, row)) return;
            if (FileTreePathHintPopup.IsOpen) ScheduleFileTreePathHintClose();
            else CloseFileTreePathHint();
        };
        row.DetachedFromVisualTree += (_, _) =>
        {
            if (ReferenceEquals(_fileTreePathHint?.Row, row)) CloseFileTreePathHint();
        };
        if (row.ContextMenu is { } menu) menu.Opened += (_, _) =>
        {
            if (ReferenceEquals(_fileTreePathHint?.Row, row)) CloseFileTreePathHint();
        };
    }

    private bool OwnsFileTreePathHint(FileTreePathHint hint) => ReferenceEquals(_workspace, hint.Workspace) &&
        hint.Workspace.ComposerDraftVisit == hint.Visit && hint.Workspace is
        { IsRightPanelOpen: true, IsFilesTab: true, IsFileTreeVisible: true, IsFileContentSearchMode: false,
          IsStaticPreview: false, IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false,
          CanShowLocalFileTreePathHint: true } &&
        hint.Row.IsAttachedToVisualTree() && hint.Row.IsEffectivelyVisible && hint.Window.IsActive &&
        hint.Row.ContextMenu?.IsOpen != true && ReferenceEquals(hint.Row.DataContext, hint.Node) &&
        ReferenceEquals(TopLevel.GetTopLevel(hint.Row), hint.Window) && hint.Workspace.VisibleFileTreeNodes.Contains(hint.Node);

    private void ScheduleFileTreePathHintClose()
    {
        CancelFileTreePathHintDelay();
        if (_fileTreePathHint is not { } hint) return;
        _fileTreePathHintDelay = DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(_fileTreePathHint, hint) &&
                (!OwnsFileTreePathHint(hint) || !(hint.Row.IsPointerOver || FileTreePathHintBody.IsPointerOver)))
                CloseFileTreePathHint();
        }, TimeSpan.FromMilliseconds(225));
    }

    private void CancelFileTreePathHintDelay()
    {
        _fileTreePathHintDelay?.Dispose();
        _fileTreePathHintDelay = null;
    }

    private void RetireFileTreePathHint(object? sender, EventArgs args) => CloseFileTreePathHint();

    private void CloseFileTreePathHint()
    {
        CancelFileTreePathHintDelay();
        if (_fileTreePathHint is not { } hint) return;
        _fileTreePathHint = null;
        hint.Window.Deactivated -= RetireFileTreePathHint;
        FileTreePathHintPopup.IsOpen = false;
        FileTreePathHintPopup.PlacementTarget = null;
        FileTreeSelectablePath.SelectionStart = FileTreeSelectablePath.SelectionEnd = 0;
        FileTreeSelectablePath.Inlines = new InlineCollection();
    }
}
