using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace LiberCode.Views;

public partial class MainWindow
{
    private void CancelTerminalFocusForComposerFocus(object? sender, FocusChangedEventArgs args) =>
        CancelTerminalFocusFromComposer(args.NewFocusedElement);

    private void CancelPendingTerminalFocusForInput(object? sender, RoutedEventArgs args)
    {
        CancelManualDrawerFocus();
        CancelTerminalFocusFromComposer(args.Source);
    }

    private void CancelTerminalFocusFromComposer(object? source)
    {
        if (source is Visual visual &&
            (ReferenceEquals(visual, ChatComposer) || ChatComposer.IsVisualAncestorOf(visual)))
            Inspector.CancelInspectorTerminalFocus();
    }
}
