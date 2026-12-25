using System.Buffers;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record DiffCurrentFileScope(MainWindowViewModel Owner,
        MainWindowViewModel.DiffReadingMemoryScope Reading, int Frame, long Visit, Window Window);
    private DiffCurrentFileScope? _diffCurrentFileScope;
    private DiffFileGroupViewModel? _diffCurrentFile;

    private void WireDiffCurrentFileContext()
    {
        InspectorDiffScroll.LayoutUpdated += (_, _) => RefreshDiffCurrentFileContext();
        InspectorDiffScroll.ScrollChanged += (_, args) =>
        {
            // Inner horizontal panning is not an outer reading position change.
            if (ReferenceEquals(args.Source, InspectorDiffScroll) && args.OffsetDelta.Y != 0)
                RefreshDiffCurrentFileContext();
        };
        DetachedFromVisualTree += (_, _) => ClearDiffCurrentFileContext();
        DataContextChanged += (_, _) => ClearDiffCurrentFileContext();
    }

    // Reuse the existing exact local, complete ordinary unified Changes scope
    // guard; it is independent of the wrap toggle state.
    private DiffCurrentFileScope? CaptureDiffCurrentFileScope() =>
        _workspace is { CanUseInspectorDiffWrap: true, CurrentDiffReadingMemoryScope: { } reading,
            CurrentDiffReadingMemoryFrame: { } frame } owner && ReferenceEquals(DataContext, owner) &&
        this.IsAttachedToVisualTree() && InspectorDiffScroll.IsAttachedToVisualTree() &&
        InspectorDiffScroll.IsEffectivelyVisible && DiffReviewFileList.IsEffectivelyVisible &&
        TopLevel.GetTopLevel(this) is Window { IsVisible: true } window
            ? new(owner, reading, frame, owner.ComposerDraftVisit, window) : null;

    private void ObserveDiffCurrentFileContext()
    {
        // Scope changes retire the prior label synchronously, even when layout
        // for the next surface has not started. A fresh actual layout may show
        // the next scope's identity; never retain the previous pathname.
        if (_diffCurrentFileScope is { } scope &&
            (CaptureDiffCurrentFileScope() != scope || _diffCurrentFile is not { } file ||
             !scope.Owner.CanUseInspectorDiffWrapFile(file)))
            ClearDiffCurrentFileContext();
    }

    private void ClearDiffCurrentFileContext()
    {
        _diffCurrentFileScope = null;
        _diffCurrentFile = null;
        if (InspectorDiffCurrentFileContext.IsVisible) InspectorDiffCurrentFileContext.IsVisible = false;
        if (InspectorDiffCurrentFileContext.Text is not null) InspectorDiffCurrentFileContext.Text = null;
        if (ToolTip.GetTip(InspectorDiffCurrentFileContext) is not null) ToolTip.SetTip(InspectorDiffCurrentFileContext, null);
        if (!string.IsNullOrEmpty(AutomationProperties.GetName(InspectorDiffCurrentFileContext)))
            AutomationProperties.SetName(InspectorDiffCurrentFileContext, "");
    }

    private void RefreshDiffCurrentFileContext()
    {
        if (CaptureDiffCurrentFileScope() is not { } scope ||
            DiffReviewFileList.GetVisualAncestors().OfType<ScrollContentPresenter>().FirstOrDefault() is not
                { IsArrangeValid: true } viewport || !ReferenceEquals(viewport.TemplatedParent, InspectorDiffScroll) ||
            viewport.Bounds.Height <= 0 ||
            FindCurrentDiffFile(scope, viewport) is not { } file || CaptureDiffCurrentFileScope() != scope)
        {
            ClearDiffCurrentFileContext();
            return;
        }
        _diffCurrentFileScope = scope;
        _diffCurrentFile = file;
        // Fixed existing star-column slot: no overlay, focus, offset or body edits.
        var path = file.RelativePath;
        if (InspectorDiffCurrentFileContext.Text != path) InspectorDiffCurrentFileContext.Text = path;
        if (!Equals(ToolTip.GetTip(InspectorDiffCurrentFileContext), path))
            ToolTip.SetTip(InspectorDiffCurrentFileContext, path);
        if (AutomationProperties.GetName(InspectorDiffCurrentFileContext) != path)
            AutomationProperties.SetName(InspectorDiffCurrentFileContext, path);
        if (!InspectorDiffCurrentFileContext.IsVisible) InspectorDiffCurrentFileContext.IsVisible = true;
    }

    private DiffFileGroupViewModel? FindCurrentDiffFile(DiffCurrentFileScope scope, ScrollContentPresenter viewport)
    {
        // Existing item containers are in visual display order. Search their
        // arranged vertical geometry, never walk every mounted patch text row.
        // Filtered/unarranged gaps may require a nearby pivot; bail conservatively
        // if none is available within the finite bound.
        var files = scope.Owner.ReviewDiffFiles;
        var lower = 0;
        var upper = files.Count - 1;
        for (var step = 0; lower <= upper && step < 32; step++)
        {
            var middle = lower + (upper - lower) / 2;
            Control? container = null;
            var index = middle;
            double top = 0, bottom = 0;
            for (var gap = 0; gap <= 12 && container is null; gap++)
            {
                if (middle - gap >= lower && TryMeasure(middle - gap, out container, out top, out bottom))
                    index = middle - gap;
                else if (gap != 0 && middle + gap <= upper &&
                         TryMeasure(middle + gap, out container, out top, out bottom))
                    index = middle + gap;
            }
            if (container is null) return null;
            if (top > 0) upper = index - 1;
            else if (bottom <= 0) lower = index + 1;
            else
            {
                var file = files[index];
                if (!scope.Owner.CanUseInspectorDiffWrapFile(file) || file.PresentedRows.Count == 0 ||
                    !IsLiteralDiffCurrentFilePath(file.RelativePath) || scope.Owner.InspectorDiffFiles.Where(candidate => candidate.RelativePath == file.RelativePath).Take(2).Count() != 1)
                    return null;
                var row = container is StackPanel { Name: "DiffChangeFileRow" } direct ? direct :
                    container.GetVisualChildren().OfType<StackPanel>().SingleOrDefault(panel => panel.Name == "DiffChangeFileRow");
                if (row is not { IsArrangeValid: true, IsEffectivelyVisible: true } ||
                    !ReferenceEquals(row.DataContext, file) || !row.IsAttachedToVisualTree() ||
                    !DiffReviewFileList.IsVisualAncestorOf(row) || !ReferenceEquals(TopLevel.GetTopLevel(row), scope.Window) ||
                    row.Children.OfType<Border>().FirstOrDefault() is not { IsArrangeValid: true } header ||
                    header.TranslatePoint(default(Point), viewport) is not { } headerTop ||
                    !double.IsFinite(headerTop.Y) || header.Bounds.Height <= 0 || headerTop.Y + header.Bounds.Height > 0 ||
                    row.Children.OfType<ScrollViewer>().SingleOrDefault(scroll => scroll.Name == "DiffUnifiedHorizontal") is not
                        { IsArrangeValid: true, IsEffectivelyVisible: true } body ||
                    !ReferenceEquals(body.DataContext, file) || !body.IsAttachedToVisualTree() || body.Bounds.Height <= 0 ||
                    body.TranslatePoint(default(Point), viewport) is not { } bodyTop ||
                    !double.IsFinite(bodyTop.Y) || bodyTop.Y >= viewport.Bounds.Height || bodyTop.Y + body.Bounds.Height <= 0)
                    return null;
                // The exact file panel crosses the viewport top below its
                // original header. Its actual unified body also intersects the
                // viewport (the narrow strip of existing hunk/full-version
                // controls can precede those rows immediately after scrolling).
                return file;
            }
        }
        return null;

        bool TryMeasure(int index, out Control? container, out double top, out double bottom)
        {
            container = null;
            top = bottom = 0;
            var file = files[index];
            if (!file.IsShown || DiffReviewFileList.ContainerFromIndex(index) is not
                    { IsArrangeValid: true, IsEffectivelyVisible: true } candidate ||
                !ReferenceEquals(candidate.DataContext, file) || !candidate.IsAttachedToVisualTree() ||
                !DiffReviewFileList.IsVisualAncestorOf(candidate) || candidate.Bounds.Height <= 0 ||
                candidate.TranslatePoint(default(Point), viewport) is not { } point ||
                !double.IsFinite(point.Y) || !double.IsFinite(candidate.Bounds.Height)) return false;
            top = point.Y;
            bottom = top + candidate.Bounds.Height;
            container = candidate;
            return true;
        }
    }

    private static bool IsLiteralDiffCurrentFilePath(string path)
    {
        // The current Git model provides the literal relative identity. Do not
        // normalize or reveal ambiguous control/format/replacement spellings
        // as a new persistent display; never access the path here.
        if (path.Length is 0 or > 1024 || path[0] == '/') return false;
        var remaining = path.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                rune.Value == 0xfffd ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
            remaining = remaining[consumed..];
        }
        return true;
    }
}
