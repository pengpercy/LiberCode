using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record SourceSelection(InlineFileReference File, string Text, SelectableTextBlock Owner,
        Range? Range = null);
    private sealed record SourceDrag(InlineFileReference File, string Text, FindTextBlock Owner,
        IPointer Pointer, int Start, int Line, IReadOnlyDictionary<int, (int Start, int Length)> Rows);
    private SourceDrag? _sourceDrag;
    private SourceSelection? _sourceSelection;

    private void WireSourceSelection()
    {
        FileLines.AddHandler(PointerPressedEvent, (_, e) =>
        {
            ClearSourceSelection();
            if (!e.GetCurrentPoint(FileLines).Properties.IsLeftButtonPressed ||
                CurrentSourceViewport() is not { } active) return;
            if (e.Source is FindTextBlock { IsSourceLine: true } line &&
                e.KeyModifiers == KeyModifiers.None && e.ClickCount == 1 && e.Pointer.Type == PointerType.Mouse &&
                _workspace is { InspectorSelectableSource: { } source } workspace)
            {
                var spans = SourceDisplaySpans(source, workspace.InspectorFileLines);
                if (line.Focus(NavigationMethod.Pointer) && line.IsFocused && FileLines.IsVisualAncestorOf(line) &&
                    CurrentSourceViewport() is { } focused && ReferenceEquals(focused.File, active.File) &&
                    ReferenceEquals(_workspace, workspace) && ReferenceEquals(workspace.InspectorSelectableSource, source) &&
                    TrySourceCaret(line, e.GetPosition(line), source, spans, out var start, out var number))
                    _sourceDrag = new(active.File, source, line, e.Pointer, start, number, spans);
            }
            if (e.Source is SelectableTextBlock) return;
            // Blank pixels beside the line number hit the transparent row,
            // not the glyph. Let text presses retain their native selection.
            var grid = e.Source as Grid ?? (e.Source as TextBlock)?.Parent as Grid;
            if (grid?.DataContext is InspectorFileLine { Number: > 0 } &&
                grid.Children.OfType<SelectableTextBlock>().FirstOrDefault() is { } owner)
                e.Handled = owner.Focus(NavigationMethod.Pointer);
        }, RoutingStrategies.Tunnel);
        FileLines.AddHandler(PointerMovedEvent, UpdateSourceDrag, RoutingStrategies.Tunnel);
        FileLines.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_sourceDrag?.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            if (_sourceSelection?.Range is not null)
            {
                if (!ExtendSourceDrag(e)) ClearSourceSelection();
                _sourceDrag = null;
                e.Pointer.Capture(null);
                e.Handled = true;
            }
            else
                _sourceDrag = null;
        }, RoutingStrategies.Tunnel);
        FileLines.AddHandler(PointerCaptureLostEvent, (_, e) =>
        {
            if (_sourceDrag?.Pointer == e.Pointer) ClearSourceSelection();
        }, RoutingStrategies.Bubble);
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
        _sourceDrag = null;
        if (_sourceSelection is not { } selection) return;
        _sourceSelection = null;
        if (selection.Range is null)
            SetSourceHighlight(false);
        else
            foreach (var row in FileLines.GetVisualDescendants().OfType<FindTextBlock>())
                row.MarkSourceSelection(0, 0);
    }

    private void UpdateSourceDrag(object? sender, PointerEventArgs e)
    {
        if (!e.GetCurrentPoint(FileLines).Properties.IsLeftButtonPressed) return;
        if (ExtendSourceDrag(e)) e.Handled = true;
    }

    private bool ExtendSourceDrag(PointerEventArgs e)
    {
        if (_sourceDrag is not { } drag || drag.Pointer != e.Pointer || e.Pointer.Captured != drag.Owner ||
            !drag.Owner.IsFocused || !FileLines.IsEffectivelyVisible ||
            CurrentSourceViewport() is not { } current || !ReferenceEquals(drag.File, current.File) ||
            !ReferenceEquals(drag.Text, _workspace?.InspectorSelectableSource)) return false;
        // Captured events target the pressed row even when the pointer is on another row.
        var at = e.GetPosition(InspectorFileViewport);
        if (!new Rect(InspectorFileViewport.Bounds.Size).Contains(at) ||
            InspectorFileViewport.InputHitTest(at) is not FindTextBlock { IsSourceLine: true } target ||
            !FileLines.IsVisualAncestorOf(target) ||
            !TrySourceCaret(target, e.GetPosition(target), drag.Text, drag.Rows, out var end, out var number))
            return _sourceSelection?.Range is not null;

        if (number == drag.Line && _sourceSelection?.Range is null) return false;
        var start = Math.Min(drag.Start, end);
        end = Math.Max(drag.Start, end);
        drag.Owner.ClearSelection();
        _sourceSelection = new(drag.File, drag.Text, drag.Owner, start..end);
        foreach (var row in FileLines.GetVisualDescendants().OfType<FindTextBlock>())
        {
            if (row.DataContext is InspectorFileLine line && drag.Rows.TryGetValue(line.Number, out var span))
            {
                var offset = Math.Clamp(start - span.Start, 0, span.Length);
                var tail = Math.Clamp(end - span.Start, 0, span.Length);
                row.MarkSourceSelection(offset, tail - offset);
            }
        }
        return true;
    }

    private static bool TrySourceCaret(FindTextBlock row, Point point, string source,
        IReadOnlyDictionary<int, (int Start, int Length)> rows, out int offset, out int number)
    {
        offset = number = 0;
        if (row.DataContext is not InspectorFileLine { Number: > 0 } line ||
            !rows.TryGetValue(line.Number, out var span) ||
            !source.AsSpan(span.Start, span.Length).SequenceEqual(row.Text.AsSpan())) return false;
        number = line.Number;
        offset = span.Start + row.SourceCaretAt(point);
        return true;
    }

    private static IReadOnlyDictionary<int, (int Start, int Length)> SourceDisplaySpans(
        string text, IReadOnlyList<InspectorFileLine> visible)
    {
        var displayed = visible.Select(line => line.Number).Where(n => n > 0).ToHashSet();
        var spans = new Dictionary<int, (int, int)>();
        var start = 0;
        for (var line = 1; displayed.Count != 0 && start <= text.Length; line++)
        {
            var separator = text.AsSpan(start).IndexOfAny('\r', '\n');
            var end = separator < 0 ? text.Length : start + separator;
            if (displayed.Remove(line)) spans.Add(line, (start, end - start));
            if (end == text.Length) break;
            start = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
        }
        return spans;
    }

    private void SetSourceHighlight(bool selected)
    {
        foreach (var row in FileLines.GetVisualDescendants().OfType<SelectableTextBlock>())
            if (row.DataContext is InspectorFileLine { Number: > 0 })
                row.Classes.Set("selectedSourceRow", selected);
    }

    private void SelectWholeSource(SelectableTextBlock row, InlineFileReference file, string text)
    {
        ClearSourceSelection();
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
            if (selection.Range is not { } range || range.Start.Value < range.End.Value)
                await CopyInspectorFileAsync(selection);
        }
        else if (args.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin))
            ClearSourceSelection();
    }
}
