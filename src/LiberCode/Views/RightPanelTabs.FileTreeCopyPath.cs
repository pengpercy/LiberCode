using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record FileTreeCopyPath(Button Row, ContextMenu Menu, FileTreeNode Node,
        MainWindowViewModel Workspace, Window Window, long Visit, string Checkout, string Query, bool Local);
    private FileTreeCopyPath? _fileTreeCopyPathMenu;
    private FileTreeCopyPath? _fileTreeCopyPathFeedbackOwner;

    private void WireFileTreeCopyPathRow(Button row)
    {
        if (row.ContextMenu is not { } menu) return;
        menu.Opened += (_, _) =>
        {
            RetireFileTreeCopyPath();
            if (row.DataContext is not FileTreeNode node || _workspace is not { } owner ||
                TopLevel.GetTopLevel(row) is not Window window) return;
            var opening = new FileTreeCopyPath(row, menu, node, owner, window,
                owner.ComposerDraftVisit, owner.InspectorViewportCheckout, owner.FileTreeSearchQuery, owner.CanShowLocalFileTreePathHint);
            if (OwnsFileTreeCopyMenu(opening)) _fileTreeCopyPathMenu = opening;
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_fileTreeCopyPathMenu?.Menu, menu)) _fileTreeCopyPathMenu = null;
        };
        row.DataContextChanged += (_, _) => RetireFileTreeCopyPathRow(row);
        row.DetachedFromVisualTree += (_, _) => RetireFileTreeCopyPathRow(row);
    }

    private bool OwnsFileTreeCopyPath(FileTreeCopyPath opening) => opening.Local && OwnsFileTreeCopyMenu(opening);

    private bool OwnsFileTreeCopyMenu(FileTreeCopyPath opening) =>
        ReferenceEquals(DataContext, opening.Workspace) && ReferenceEquals(_workspace, opening.Workspace) &&
        opening.Workspace.ComposerDraftVisit == opening.Visit &&
        opening.Workspace.InspectorViewportCheckout == opening.Checkout &&
        opening.Workspace.FileTreeSearchQuery == opening.Query &&
        opening.Workspace.CanShowLocalFileTreePathHint == opening.Local &&
        opening.Workspace is { CanUseFileTreeClipboardMenu: true, IsRightPanelOpen: true, IsFilesTab: true, IsFileTreeVisible: true, IsFileContentSearchMode: false,
            IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false } &&
        opening.Row.IsEffectivelyVisible && opening.Row.IsEffectivelyEnabled &&
        InspectorFileTreeRows.IsVisualAncestorOf(opening.Row) &&
        ReferenceEquals(opening.Row.DataContext, opening.Node) && ReferenceEquals(opening.Row.ContextMenu, opening.Menu) &&
        opening.Window.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(opening.Row), opening.Window) &&
        opening.Workspace.VisibleFileTreeNodes.Any(node => ReferenceEquals(node, opening.Node));

    private void RetireFileTreeCopyPathRow(Button row)
    {
        if (ReferenceEquals(_fileTreeCopyPathMenu?.Row, row) ||
            ReferenceEquals(_fileTreeCopyPathFeedbackOwner?.Row, row))
            RetireFileTreeCopyPath();
    }

    private void RetireInvalidFileTreeCopyPath()
    {
        if ((_fileTreeCopyPathMenu ?? _fileTreeCopyPathFeedbackOwner) is { } active && !OwnsFileTreeCopyMenu(active))
            RetireFileTreeCopyPath();
    }

    private void RetireFileTreeCopyPath()
    {
        _fileTreeCopyPathMenu = null;
        _fileTreeCopyPathFeedbackOwner = null;
        FileTreeCopyPathFeedback.IsVisible = false;
    }

    private async void FileTreeCopyFullPathClick(object? sender, RoutedEventArgs args)
    {
        if (_fileTreeCopyPathMenu is not { } opening || !opening.Menu.IsOpen ||
            sender is not MenuItem { Name: "CopyFileTreeFullPath", IsEffectivelyVisible: true, IsEffectivelyEnabled: true } item ||
            !opening.Menu.Items.Contains(item) || !ReferenceEquals(item.Tag, opening.Node) ||
            !OwnsFileTreeCopyPath(opening)) return;

        _fileTreeCopyPathMenu = null;
        _fileTreeCopyPathFeedbackOwner = opening;
        bool Current() => ReferenceEquals(_fileTreeCopyPathFeedbackOwner, opening) && OwnsFileTreeCopyPath(opening);
        var attempted = false;
        var denied = false;
        // This action copies only the pathname already shown by the tree. The
        // observer handles platform exceptions without exposing their contents.
        var completed = await WindowClipboardWrites.For(opening.Window).TryCopyTextAsync(opening.Node.FullPath, async text =>
        {
            if (!Current()) return;
            attempted = true;
            if (InspectorClipboardWriter is { } write) denied = !await write(text);
            else if (opening.Window.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            else denied = true;
        });
        if (Current() && attempted && (!completed || denied))
            ShowFileTreeCopyFailure("无法复制文件路径。");
    }

    private void ShowFileTreeCopyFailure(string message)
    {
        FileTreeCopyPathFeedback.Text = UiText.T(message);
        FileTreeCopyPathFeedback.IsVisible = true;
    }

    private async void FileTreeCopyMentionClick(object? sender, RoutedEventArgs args)
    {
        if (_fileTreeCopyPathMenu is not { } opening || !opening.Menu.IsOpen ||
            sender is not MenuItem { Name: "CopyFileTreeMention", IsEffectivelyVisible: true, IsEffectivelyEnabled: true } item ||
            !opening.Menu.Items.Contains(item) || !ReferenceEquals(item.Tag, opening.Node) ||
            !OwnsFileTreeCopyMenu(opening)) return;

        _fileTreeCopyPathMenu = null;
        _fileTreeCopyPathFeedbackOwner = opening;
        var relative = opening.Node.RelativePath;
        var clipboard = opening.Window.Clipboard;
        bool Current() => ReferenceEquals(_fileTreeCopyPathFeedbackOwner, opening) &&
            OwnsFileTreeCopyMenu(opening) && opening.Node.RelativePath == relative &&
            ReferenceEquals(opening.Window.Clipboard, clipboard);

        // Lexical conversion of the already displayed local row only. No
        // path lookup, file read, provider operation or draft edit. Directory
        // rows use the same readable-link contract. Nonlocal mounted rows
        // retain the original raw mention spelling, not new canonical claims.
        var mention = opening.Local
            ? LocalFileTreeMention(relative)
            : $"@{relative}";
        if (mention is null || clipboard is null)
        {
            if (Current()) ShowFileTreeCopyFailure("无法复制文件提及。");
            return;
        }

        var attempted = false;
        var completed = await WindowClipboardWrites.For(opening.Window).TryCopyTextAsync(mention, async text =>
        {
            // Clipboard notification is synchronous and can retire the menu
            // owner before the platform write actually begins.
            if (!Current()) return;
            attempted = true;
            await clipboard.SetTextAsync(text);
        });
        if (Current() && attempted && !completed)
            ShowFileTreeCopyFailure("无法复制文件提及。");
    }

    private void FileTreeMentionInChatClick(object? sender, RoutedEventArgs args)
    {
        if (_fileTreeCopyPathMenu is not { } opening || !opening.Menu.IsOpen ||
            sender is not MenuItem { Name: "AddFileTreeMentionToConversation", IsEffectivelyVisible: true, IsEffectivelyEnabled: true } item ||
            !opening.Menu.Items.Contains(item) || !ReferenceEquals(item.Tag, opening.Node) ||
            !OwnsFileTreeCopyMenu(opening)) return;

        // Consume the same current mounted Files menu lease as Copy Mention.
        // No filesystem lookup: only the cached row's already displayed path.
        _fileTreeCopyPathMenu = null;
        _fileTreeCopyPathFeedbackOwner = opening;
        var relative = opening.Node.RelativePath;
        bool Current() => ReferenceEquals(_fileTreeCopyPathFeedbackOwner, opening) &&
            OwnsFileTreeCopyMenu(opening) && opening.Node.RelativePath == relative;
        // Close the owned popup before focusing the main-window editor.
        // The consumed lease remains exact if popup closure changes focus.
        opening.Menu.Close();
        var mention = opening.Local ? LocalFileTreeMention(relative) :
            string.IsNullOrWhiteSpace(relative) ? null : "@" + relative;
        if (mention is null || opening.Window is not MainWindow window ||
            window.FindControl<Composer>("ChatComposer") is not { } composer ||
            !composer.TryAppendFileTreeMention(window, opening.Workspace, opening.Visit, mention, Current))
        {
            if (Current()) ShowFileTreeCopyFailure("无法将文件提及添加到对话。");
        }
    }

    private static string? LocalFileTreeMention(string relative) =>
        relative.Length is > 0 and <= 4096 && relative[0] is not ('/' or '\\') && !Path.IsPathRooted(relative) &&
        !(relative.Length >= 3 && char.IsAsciiLetter(relative[0]) && relative[1] == ':' &&
            relative[2] is '/' or '\\') &&
        !relative.Split('/', '\\').Any(part => part is "" or "." or "..")
            ? ComposerFileLink.SerializeReadableSelection(relative) : null;
}
