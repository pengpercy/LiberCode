using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record FileTabCopyPath(Button Tab, ContextMenu Menu, MenuItem Item,
        InlineFileReference File, MainWindowViewModel Workspace, Window Window, string RelativePath, Func<bool> OwnsTab)
    {
        internal bool Consumed { get; set; }
    }

    private FileTabCopyPath? _fileTabCopyPath;

    private void OpenInspectorFileTabCopyPathMenu(ContextMenu menu)
    {
        RetireInspectorFileTabCopyPath();
        var item = menu.Items.OfType<MenuItem>().SingleOrDefault(value => value.Name == "CopyInspectorFileTabPath");
        if (item is null) return;
        item.IsVisible = false;
        if (item.Tag is not InlineFileReference file || _workspace is not { } owner ||
            !ReferenceEquals(DataContext, owner)) return;
        var tab = InspectorOpenFileTabs.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            ReferenceEquals(button.ContextMenu, menu) && ReferenceEquals(button.Tag, file) &&
            ReferenceEquals(OwnedFileTabButton(button), button));
        if (tab is null || TopLevel.GetTopLevel(tab) is not Window window ||
            owner.CaptureInspectorFileTabCopyPath(file) is not { } source) return;
        var opening = new FileTabCopyPath(tab, menu, item, file, owner, window, source.RelativePath, source.Current);
        if (!OwnsInspectorFileTabCopyPath(opening)) return;
        _fileTabCopyPath = opening;
        tab.DataContextChanged += InspectorFileTabCopyPathDataContextChanged;
        tab.DetachedFromVisualTree += InspectorFileTabCopyPathDetached;
        window.Deactivated += InspectorFileTabCopyPathWindowDeactivated;
        item.IsVisible = true;
    }

    private bool OwnsInspectorFileTabCopyPath(FileTabCopyPath opening) =>
        ReferenceEquals(_workspace, opening.Workspace) && ReferenceEquals(DataContext, opening.Workspace) &&
        opening.OwnsTab() && opening.Window.IsVisible && opening.Window.IsActive &&
        ReferenceEquals(TopLevel.GetTopLevel(this), opening.Window) &&
        ReferenceEquals(TopLevel.GetTopLevel(opening.Tab), opening.Window) &&
        ReferenceEquals(OwnedFileTabButton(opening.Tab), opening.Tab) &&
        ReferenceEquals(opening.Tab.Tag, opening.File) && ReferenceEquals(opening.Tab.ContextMenu, opening.Menu) &&
        opening.Menu.Items.Contains(opening.Item) && ReferenceEquals(opening.Item.Tag, opening.File);

    private void InspectorFileTabCopyPathMenuClosed(object? sender, RoutedEventArgs args)
    {
        if (_fileTabCopyPath is { Consumed: false } opening && ReferenceEquals(sender, opening.Menu))
            RetireInspectorFileTabCopyPath();
    }

    private void InspectorFileTabCopyPathDataContextChanged(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _fileTabCopyPath?.Tab)) RetireInspectorFileTabCopyPath();
    }

    private void InspectorFileTabCopyPathDetached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        if (ReferenceEquals(sender, _fileTabCopyPath?.Tab)) RetireInspectorFileTabCopyPath();
    }

    private void InspectorFileTabCopyPathWindowDeactivated(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _fileTabCopyPath?.Window)) RetireInspectorFileTabCopyPath();
    }

    private void RetireInvalidInspectorFileTabCopyPath()
    {
        if (_fileTabCopyPath is { } opening && !OwnsInspectorFileTabCopyPath(opening))
            RetireInspectorFileTabCopyPath();
    }

    private void RetireInspectorFileTabCopyPath()
    {
        if (_fileTabCopyPath is not { } opening) return;
        _fileTabCopyPath = null;
        opening.Tab.DataContextChanged -= InspectorFileTabCopyPathDataContextChanged;
        opening.Tab.DetachedFromVisualTree -= InspectorFileTabCopyPathDetached;
        opening.Window.Deactivated -= InspectorFileTabCopyPathWindowDeactivated;
        opening.Item.IsVisible = false;
    }

    private async void CopyInspectorFileTabPathClick(object? sender, RoutedEventArgs args)
    {
        if (_fileTabCopyPath is not { Consumed: false } opening || !opening.Menu.IsOpen ||
            !ReferenceEquals(sender, opening.Item) || !opening.Item.IsEffectivelyEnabled ||
            !opening.Item.IsEffectivelyVisible || !OwnsInspectorFileTabCopyPath(opening)) return;

        opening.Consumed = true;
        var clipboard = opening.Window.Clipboard;
        bool Current() => ReferenceEquals(_fileTabCopyPath, opening) && OwnsInspectorFileTabCopyPath(opening) &&
            ReferenceEquals(opening.Window.Clipboard, clipboard);
        try
        {
            if (clipboard is null)
            {
                if (Current()) opening.Workspace.InspectorCopyFeedback = UiText.T("无法复制文件路径。");
                return;
            }

            var attempted = false;
            var completed = await WindowClipboardWrites.For(opening.Window).TryCopyTextAsync(opening.RelativePath, async text =>
            {
                // The observer can synchronously retire an owner before actual
                // clipboard handoff. Never copy a stale or replaced tab visit.
                if (!Current()) throw new OperationCanceledException();
                attempted = true;
                await clipboard.SetTextAsync(text);
            });
            if (Current() && attempted && !completed)
                opening.Workspace.InspectorCopyFeedback = UiText.T("无法复制文件路径。");
        }
        finally
        {
            if (ReferenceEquals(_fileTabCopyPath, opening)) RetireInspectorFileTabCopyPath();
        }
    }
}
