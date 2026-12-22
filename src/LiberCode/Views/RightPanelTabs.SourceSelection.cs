using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
    private DispatcherTimer? _sourceDragEdgeTimer;
    private (SourceDrag Drag, Point Point, int Direction)? _sourceDragEdge;
    private const double SourceEdgeBand = 9;
    private const double SourceOutsideDragAllowance = 48;
    private const double SourceScrollPerTick = 28;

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
            StopSourceEdgeScroll();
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
        StopSourceEdgeScroll();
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
        if (!e.GetCurrentPoint(FileLines).Properties.IsLeftButtonPressed)
        {
            StopSourceEdgeScroll();
            return;
        }
        if (_sourceDrag is not { } drag || e.Pointer != drag.Pointer || !OwnsSourceDrag(drag)) return;
        var at = e.GetPosition(InspectorFileViewport);
        UpdateSourceEdgeScroll(drag, at);
        if (ExtendSourceDragAt(drag, at)) e.Handled = true;
    }

    private bool OwnsSourceDrag(SourceDrag drag) =>
        ReferenceEquals(_sourceDrag, drag) && ReferenceEquals(drag.Pointer.Captured, drag.Owner) &&
        drag.Owner.IsFocused && FileLines.IsEffectivelyVisible && FileLines.IsVisualAncestorOf(drag.Owner) &&
        CurrentSourceViewport() is { } current && ReferenceEquals(drag.File, current.File) &&
        ReferenceEquals(drag.Text, _workspace?.InspectorSelectableSource);

    private bool ExtendSourceDrag(PointerEventArgs e) =>
        _sourceDrag is { } drag && drag.Pointer == e.Pointer && OwnsSourceDrag(drag) &&
        ExtendSourceDragAt(drag, e.GetPosition(InspectorFileViewport));

    private void StopSourceEdgeScroll()
    {
        _sourceDragEdge = null;
        _sourceDragEdgeTimer?.Stop();
    }

    private void UpdateSourceEdgeScroll(SourceDrag drag, Point at)
    {
        var limit = Math.Max(0, InspectorFileViewport.Extent.Height - InspectorFileViewport.Viewport.Height);
        var offset = InspectorFileViewport.Offset.Y;
        var direction = SourceEdgeDirection(at);
        if (direction == 0 || direction < 0 && offset <= 0 || direction > 0 && offset >= limit)
        {
            StopSourceEdgeScroll();
            return;
        }

        _sourceDragEdge = (drag, at, direction);
        if (_sourceDragEdgeTimer is null)
        {
            _sourceDragEdgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(36) };
            _sourceDragEdgeTimer.Tick += SourceEdgeScrollTick;
        }
        if (!_sourceDragEdgeTimer.IsEnabled) _sourceDragEdgeTimer.Start();
    }

    private int SourceEdgeDirection(Point at)
    {
        var width = Math.Min(InspectorFileViewport.Bounds.Width, InspectorFileViewport.Viewport.Width);
        var height = Math.Min(InspectorFileViewport.Bounds.Height, InspectorFileViewport.Viewport.Height);
        if (width <= 2 || height <= SourceEdgeBand * 2 || at.X < 0 || at.X >= width) return 0;
        if (at.Y >= -SourceOutsideDragAllowance && at.Y <= SourceEdgeBand) return -1;
        return at.Y >= height - SourceEdgeBand && at.Y <= height + SourceOutsideDragAllowance ? 1 : 0;
    }

    private void SourceEdgeScrollTick(object? sender, EventArgs args)
    {
        if (_sourceDragEdge is not { } edge || !OwnsSourceDrag(edge.Drag) ||
            SourceEdgeDirection(edge.Point) != edge.Direction)
        {
            StopSourceEdgeScroll();
            return;
        }

        var viewport = InspectorFileViewport;
        var height = Math.Min(viewport.Bounds.Height, viewport.Viewport.Height);
        if (height <= SourceEdgeBand * 2)
        {
            StopSourceEdgeScroll();
            return;
        }

        // Use arranged pixels from the preceding layout. Capture still belongs
        // to the first row; only the mapped end advances through the viewport.
        var y = edge.Direction < 0 ? 3 : height - 4;
        for (var step = 0; step < 16; step++)
        {
            var point = new Point(edge.Point.X, y - step * edge.Direction);
            if (TryGetSourceDragTarget(edge.Drag, point, out var end, out var line))
            {
                ApplySourceDragEnd(edge.Drag, end, line);
                break;
            }
        }

        var before = viewport.Offset;
        var maximum = Math.Max(0, viewport.Extent.Height - viewport.Viewport.Height);
        var next = Math.Clamp(before.Y + edge.Direction * SourceScrollPerTick, 0, maximum);
        if (next == before.Y)
        {
            StopSourceEdgeScroll();
            return;
        }
        viewport.Offset = new(before.X, next);
    }

    private bool TryGetSourceDragTarget(SourceDrag drag, Point at, out int end, out int number)
    {
        end = number = 0;
        return new Rect(InspectorFileViewport.Bounds.Size).Contains(at) &&
            InspectorFileViewport.InputHitTest(at) is FindTextBlock { IsSourceLine: true } target &&
            FileLines.IsVisualAncestorOf(target) && InspectorFileViewport.TranslatePoint(at, target) is { } point &&
            TrySourceCaret(target, point, drag.Text, drag.Rows, out end, out number);
    }

    private bool ExtendSourceDragAt(SourceDrag drag, Point at) =>
        TryGetSourceDragTarget(drag, at, out var end, out var number)
            ? ApplySourceDragEnd(drag, end, number) : _sourceSelection?.Range is not null;

    private bool ApplySourceDragEnd(SourceDrag drag, int end, int number)
    {

        if (number == drag.Line && _sourceSelection?.Range is null) return false;
        var start = Math.Min(drag.Start, end);
        end = Math.Max(drag.Start, end);
        var range = start..end;
        if (_sourceSelection is { Range: { } current } && current.Equals(range)) return true;
        drag.Owner.ClearSelection();
        _sourceSelection = new(drag.File, drag.Text, drag.Owner, range);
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
