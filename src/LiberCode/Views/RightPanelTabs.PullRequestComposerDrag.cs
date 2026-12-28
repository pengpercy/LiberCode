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
    // Only the opaque in-process grant travels; no URL/text/files are exposed
    // to other windows or desktop drop targets by this native feature.
    internal static readonly DataFormat<string> PullRequestComposerDragFormat =
        DataFormat.CreateStringApplicationFormat("libercode-composer-pull-request-grant");

    internal Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>>?
        PullRequestComposerDragTransport { get; set; }

    private sealed record PullRequestDragPress(Button Button, PullRequestItemViewModel Row,
        InspectorReviewDraftSource Source, MainWindowViewModel Owner, MainWindow Window,
        long Visit, PointerPressedEventArgs Start, Point Position);
    private sealed record PullRequestDragVisual(PullRequestDragPress Press, MainWindowViewModel.PullRequestComposerDrag Grant);
    private readonly ConditionalWeakTable<Button, object> _wiredPullRequestDragRows = new();
    private PullRequestDragPress? _pullRequestDragPress;
    private PullRequestDragVisual? _pullRequestDragVisual;

    private void EnablePullRequestComposerDrag(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button row || _wiredPullRequestDragRows.TryGetValue(row, out _)) return;
        _wiredPullRequestDragRows.Add(row, new object());
        row.AddHandler(PointerPressedEvent, (_, input) =>
        {
            _pullRequestDragPress = row.DataContext is PullRequestItemViewModel { ReviewDraftSource: { } source } pr &&
                DataContext is MainWindowViewModel vm && TopLevel.GetTopLevel(this) is MainWindow window &&
                IsMountedPullRequestRow(row, pr, window, vm) &&
                input.Pointer.Type == PointerType.Mouse && input.ClickCount == 1 &&
                input.KeyModifiers == KeyModifiers.None &&
                input.GetCurrentPoint(row).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed &&
                input.GetCurrentPoint(row).Properties.IsLeftButtonPressed
                ? new(row, pr, source, vm, window, vm.ComposerDraftVisit, input, input.GetPosition(this)) : null;
        }, RoutingStrategies.Tunnel);
        row.PointerReleased += (_, _) => { if (_pullRequestDragPress?.Button == row) _pullRequestDragPress = null; };
        row.PointerCaptureLost += (_, _) => { if (_pullRequestDragPress?.Button == row) _pullRequestDragPress = null; };
        row.PointerMoved += StartPullRequestComposerDrag;
    }

    private bool IsMountedPullRequestRow(Button row, PullRequestItemViewModel model, MainWindow window, MainWindowViewModel owner) =>
        ReferenceEquals(window.FindControl<RightPanelTabs>("Inspector"), this) &&
        ReferenceEquals(window.DataContext, owner) && ReferenceEquals(DataContext, owner) &&
        ReferenceEquals(TopLevel.GetTopLevel(this), window) && ReferenceEquals(TopLevel.GetTopLevel(row), window) &&
        window.IsActive && window.IsVisible && row.IsEffectivelyVisible && row.IsEffectivelyEnabled &&
        ReferenceEquals(row.DataContext, model) && this.IsVisualAncestorOf(row);

    internal bool OwnsMountedPullRequestDrag(MainWindowViewModel.PullRequestComposerDrag grant, MainWindow window,
        MainWindowViewModel owner) =>
        _pullRequestDragVisual is { } visual && ReferenceEquals(visual.Grant, grant) &&
        ReferenceEquals(visual.Press.Owner, owner) && ReferenceEquals(visual.Press.Window, window) &&
        ReferenceEquals(visual.Press.Source, grant.Source) &&
        IsMountedPullRequestRow(visual.Press.Button, grant.Row, window, owner);

    private async void StartPullRequestComposerDrag(object? sender, PointerEventArgs args)
    {
        if (_pullRequestDragPress is not { } press || !ReferenceEquals(sender, press.Button) ||
            !ReferenceEquals(press.Start.Pointer, args.Pointer) ||
            !IsMountedPullRequestRow(press.Button, press.Row, press.Window, press.Owner) ||
            !ReferenceEquals(press.Row.ReviewDraftSource, press.Source) ||
            !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (args.KeyModifiers != KeyModifiers.None)
        {
            _pullRequestDragPress = null;
            return;
        }
        var delta = args.GetPosition(this) - press.Position;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 7) return;
        _pullRequestDragPress = null;
        if (_pullRequestDragVisual is not null ||
            press.Owner.BeginPullRequestComposerDrag(press.Row, press.Source, press.Window, press.Visit) is not { } grant)
            return;
        var visual = new PullRequestDragVisual(press, grant);
        _pullRequestDragVisual = visual;
        void Retire(object? _, EventArgs __) => press.Owner.EndPullRequestComposerDrag(grant);
        press.Button.DetachedFromVisualTree += Retire;
        press.Button.DataContextChanged += Retire;
        DataContextChanged += Retire;
        press.Window.DataContextChanged += Retire;
        press.Window.Deactivated += Retire;
        args.Handled = true;
        try
        {
            args.Pointer.Capture(null);
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(PullRequestComposerDragFormat, grant.Token));
            if (PullRequestComposerDragTransport is { } transport)
                await transport(press.Start, transfer, DragDropEffects.Move);
            else await DragDrop.DoDragDropAsync(press.Start, transfer, DragDropEffects.Move);
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or OperationCanceledException) { }
        finally
        {
            press.Button.DetachedFromVisualTree -= Retire;
            press.Button.DataContextChanged -= Retire;
            DataContextChanged -= Retire;
            press.Window.DataContextChanged -= Retire;
            press.Window.Deactivated -= Retire;
            if (ReferenceEquals(_pullRequestDragVisual, visual)) _pullRequestDragVisual = null;
            press.Owner.EndPullRequestComposerDrag(grant);
        }
    }
}
