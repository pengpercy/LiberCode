using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    internal static readonly DataFormat<string> FileMentionTransferFormat =
        DataFormat.CreateStringApplicationFormat("libercode-composer-file-mention");
    internal static readonly DataFormat<string> FileMentionGrantFormat =
        DataFormat.CreateStringApplicationFormat("libercode-composer-file-mention-grant");

    internal Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>>? FileMentionDragTransport { get; set; }
    private sealed record FileMentionPress(Button Button, FileTreeNode Node, MainWindowViewModel Owner, PointerPressedEventArgs Start, Point Position);
    private readonly ConditionalWeakTable<Button, object> _wiredFileMentionRows = new();
    private FileMentionPress? _fileMentionPress;

    private void EnableFileMentionDrag(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button row) return;
        FileTreeSearchLabelChanged(row, EventArgs.Empty);
        if (_wiredFileMentionRows.TryGetValue(row, out _)) return;
        _wiredFileMentionRows.Add(row, new object());
        row.AddHandler(PointerPressedEvent, (_, input) =>
        {
            _fileMentionPress = row.DataContext is FileTreeNode node && (!node.IsDirectory || OperatingSystem.IsLinux()) && DataContext is MainWindowViewModel vm &&
                input.Pointer.Type == PointerType.Mouse && input.GetCurrentPoint(row).Properties.IsLeftButtonPressed
                ? new(row, node, vm, input, input.GetPosition(this)) : null;
        }, RoutingStrategies.Tunnel);
        row.PointerReleased += (_, _) => { if (_fileMentionPress?.Button == row) _fileMentionPress = null; };
        row.PointerCaptureLost += (_, _) => { if (_fileMentionPress?.Button == row) _fileMentionPress = null; };
        row.PointerMoved += StartFileMentionDrag;
        WireFileTreePathHintRow(row);
        WireFileTreeCopyPathRow(row);
    }

    private void FileTreeSearchLabelChanged(object? sender, EventArgs args)
    {
        if (sender is not Button row) return;
        if (ReferenceEquals(_fileTreePathHint?.Row, row)) CloseFileTreePathHint();
        ToolTip.SetTip(row, row.DataContext is FileTreeNode { IsNameSearchResult: true } node
            ? new LiberCode.Controls.FileTreeMatchText { Name = "FileTreeMatchPath", Value = node.SearchDisplayPath,
                MatchIndices = node.PathMatchIndices, MaxWidth = 450, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
            : null);
        ToolTip.SetServiceEnabled(row, row.DataContext is not FileTreeNode { IsNameSearchResult: true } ||
            _workspace?.CanShowLocalFileTreePathHint != true);
    }

    private async void StartFileMentionDrag(object? sender, PointerEventArgs args)
    {
        if (_fileMentionPress is not { } press || !ReferenceEquals(sender, press.Button) ||
            !ReferenceEquals(press.Start.Pointer, args.Pointer) || !press.Button.IsEffectivelyVisible ||
            !ReferenceEquals(press.Button.DataContext, press.Node) || !ReferenceEquals(DataContext, press.Owner) ||
            !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var delta = args.GetPosition(this) - press.Position;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 7) return;

        _fileMentionPress = null;
        var folderWindow = press.Node.IsDirectory && InspectorFileTreeRows.IsVisualAncestorOf(press.Button) &&
            TopLevel.GetTopLevel(press.Button) is Window { IsVisible: true, IsActive: true } window &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) ? window : null;
        if (press.Owner.BeginFileMentionDrag(press.Node, folderWindow) is not { } drag) return;
        args.Handled = true;
        var completedMove = false;
        try
        {
            args.Pointer.Capture(null);
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(FileMentionTransferFormat, drag.Markdown));
            transfer.Add(DataTransferItem.Create(FileMentionGrantFormat, drag.Token));
            var result = FileMentionDragTransport is { } transport
                ? await transport(press.Start, transfer, DragDropEffects.Move)
                : await DragDrop.DoDragDropAsync(press.Start, transfer, DragDropEffects.Move);
            completedMove = result == DragDropEffects.Move;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
            // Cancellation or unavailable system drag never changes the draft.
        }
        finally { press.Owner.EndFileMentionDrag(drag, completedMove); }
    }
}
