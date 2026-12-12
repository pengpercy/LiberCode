using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private Control? _dismissedDiffHunkReview;

    internal bool RouteDiffHunkReviewEscape(KeyEventArgs args)
    {
        if (args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None ||
            _workspace is not { IsRightPanelOpen: true, IsDiffTab: true } vm ||
            args.Source is not Control origin || !this.IsVisualAncestorOf(origin)) return false;

        if (_dismissedDiffHunkReview is { IsFocused: true, DataContext: DiffHunkRow { IsReviewOpen: false } row } previous &&
            (origin == previous || previous.IsVisualAncestorOf(origin)) && vm.InspectorHunks?.Rows.Contains(row) == true)
        {
            _dismissedDiffHunkReview = null;
            vm.ToggleRightPanelCommand.Execute(null);
            return args.Handled = true;
        }

        var draft = origin.Name == "DiffHunkReviewDraft" ? origin :
            origin.GetVisualAncestors().OfType<Control>().FirstOrDefault(control => control.Name == "DiffHunkReviewDraft");
        if (draft is not { IsEffectivelyVisible: true }) return false;
        // Composing text may consume Escape; bypass the global shortcut without swallowing the event.
        if (draft.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => presenter.PreeditText is { Length: > 0 }))
            return true;
        return args.Handled = CancelDiffHunkDraft(draft);
    }

    private void CancelDiffHunkReview(object? sender, RoutedEventArgs args)
    {
        if (sender is Control control) args.Handled = CancelDiffHunkDraft(control);
    }

    private bool CancelDiffHunkDraft(Control source)
    {
        if (_workspace is not { IsRightPanelOpen: true, IsDiffTab: true } vm ||
            source.DataContext is not DiffHunkRow { IsReviewOpen: true } row ||
            vm.InspectorHunks?.Rows.Contains(row) != true ||
            source.GetVisualAncestors().OfType<Control>().FirstOrDefault(control => control.Name == "DiffHunkReviewRow") is not { } host ||
            host.GetVisualDescendants().OfType<Control>().SingleOrDefault(control => control.Name ==
                (row.HasStoredReview ? "EditDiffHunkReviewButton" : "DiffHunkReviewToggle")) is not { } invoker)
            return false;

        _dismissedDiffHunkReview = invoker.Focus() ? invoker : null;
        row.Note = "";
        row.IsReviewOpen = false;
        return true;
    }

    private void ClearDismissedDiffHunkReview(object? sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _dismissedDiffHunkReview)) _dismissedDiffHunkReview = null;
    }
}
