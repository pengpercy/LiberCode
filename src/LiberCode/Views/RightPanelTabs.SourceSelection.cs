using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record SourceSelection(InlineFileReference File, string Text, SelectableTextBlock Owner);
    private SourceSelection? _sourceSelection;

    private void WireSourceSelection()
    {
        FileLines.AddHandler(PointerPressedEvent, (_, e) =>
        {
            ClearSourceSelection();
            if (!e.GetCurrentPoint(FileLines).Properties.IsLeftButtonPressed ||
                e.Source is SelectableTextBlock || CurrentSourceViewport() is null) return;
            // Blank pixels beside the line number hit the transparent row,
            // not the glyph. Let text presses retain their native selection.
            var grid = e.Source as Grid ?? (e.Source as TextBlock)?.Parent as Grid;
            if (grid?.DataContext is InspectorFileLine { Number: > 0 } &&
                grid.Children.OfType<SelectableTextBlock>().FirstOrDefault() is { } owner)
                e.Handled = owner.Focus(NavigationMethod.Pointer);
        }, RoutingStrategies.Tunnel);
        FileLines.AddHandler(KeyDownEvent, SourceSelectionKey, RoutingStrategies.Tunnel);
        FileLines.LostFocus += (_, _) => ClearSourceSelection();
        FileLines.DetachedFromVisualTree += (_, _) => ClearSourceSelection();
    }

    private bool OwnsSourceSelection(SourceSelection selection) =>
        ReferenceEquals(selection, _sourceSelection) && selection.Owner.IsFocused &&
        selection.Owner.SelectionStart == selection.Owner.SelectionEnd &&
        FileLines.IsEffectivelyVisible && CurrentSourceViewport() is { } active &&
        ReferenceEquals(active.File, selection.File) && ReferenceEquals(_workspace?.InspectorSelectableSource, selection.Text);

    private void ClearSourceSelection()
    {
        if (_sourceSelection is null) return;
        _sourceSelection = null;
        SetSourceHighlight(false);
    }

    private void SetSourceHighlight(bool selected)
    {
        foreach (var row in FileLines.GetVisualDescendants().OfType<SelectableTextBlock>())
            if (row.DataContext is InspectorFileLine { Number: > 0 })
                row.Classes.Set("selectedSourceRow", selected);
    }

    private void SelectWholeSource(SelectableTextBlock row, InlineFileReference file, string text)
    {
        row.ClearSelection();
        _sourceSelection = new(file, text, row);
        SetSourceHighlight(true);
    }

    private async void SourceSelectionKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.Source is not SelectableTextBlock { IsFocused: true } row ||
            row.DataContext is not InspectorFileLine { Number: > 0 } || !FileLines.IsEffectivelyVisible ||
            CurrentSourceViewport() is not { } active || _workspace?.InspectorSelectableSource is not { } text) return;

        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers == primary && args.Key == Key.A)
        {
            args.Handled = true;
            SelectWholeSource(row, active.File, text);
        }
        else if (args.KeyModifiers == primary && args.Key == Key.C &&
            _sourceSelection is { } selection && OwnsSourceSelection(selection))
        {
            args.Handled = true;
            await CopyInspectorFileAsync(selection);
        }
        else if (args.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin))
            ClearSourceSelection();
    }
}
