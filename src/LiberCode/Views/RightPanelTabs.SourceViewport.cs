using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MainWindowViewModel.FileViewportKey? _sourceViewportOwner;
    private InlineFileReference? _sourceViewportFile;
    private bool _sourceViewportPending;
    private MainWindowViewModel.InspectorSourceRevealRequest? _pendingSourceReveal;
    private MainWindowViewModel.InspectorSourceRevealRequest? _appliedSourceReveal;

    private void WireInspectorSourceViewport()
    {
        WireSourceSelection();
        WireInspectorSourceWrap();
        WireInspectorSourceSyntax();
        WirePreviewFind();
        WireFileReviewCopy();
        WireRevealActiveFileInTree();
        WireInspectorSiblingFiles();
        WireInspectorHostFileLocation();
        InspectorFileViewport.ScrollChanged += (_, change) =>
        {
            // Layout changes while switching files are not a user's saved scroll position.
            if (!ReferenceEquals(change.Source, InspectorFileViewport) || _sourceNoWrap || _sourceWrapAnchor is not null ||
                _sourceViewportPending || change.OffsetDelta.Y == 0 ||
                change.ExtentDelta.Y != 0 || change.ViewportDelta.Y != 0 ||
                CurrentSourceViewport() is not { } current || !MainWindowViewModel.SameSourceViewport(_sourceViewportOwner, current.Key) ||
                !ReferenceEquals(_sourceViewportFile, current.File) || !string.IsNullOrEmpty(current.File.LineRange) ||
                !InspectorFileViewport.IsEffectivelyVisible || !FileLines.IsEffectivelyVisible) return;
            _workspace?.SetSourceViewport(current.Key, InspectorFileViewport.Offset.Y);
        };
        InspectorFileViewport.LayoutUpdated += (_, _) =>
        {
            if (_sourceViewportPending) TryRestoreInspectorSourceViewport();
        };
    }

    private void ResetInspectorSourceViewport()
    {
        ClearActiveSourceViewport();
        ScheduleSourceViewportRestore();
    }

    private void ClearActiveSourceViewport()
    {
        ++_reviewViewGeneration;
        ClearSourceSelection();
        ClearPreviewFind();
        RetireInspectorSourceWrap();
        RetireInspectorSourceSyntax();
        _sourceViewportFile = null;
        _sourceViewportOwner = null;
        _sourceViewportPending = false;
        _pendingSourceReveal = null;
        _appliedSourceReveal = null;
    }

    private void ObserveInspectorSourceViewport(string? name)
    {
        if (name is not (nameof(MainWindowViewModel.ActiveInspectorFile) or nameof(MainWindowViewModel.ActiveThread) or
            nameof(MainWindowViewModel.DraftProject) or nameof(MainWindowViewModel.IsFileViewerVisible) or
            nameof(MainWindowViewModel.IsFilesTab) or nameof(MainWindowViewModel.IsRightPanelOpen) or
            nameof(MainWindowViewModel.IsInspectorTextEditing) or nameof(MainWindowViewModel.InspectorFileLines) or
            nameof(MainWindowViewModel.InspectorSourceReveal))) return;
        if (name == nameof(MainWindowViewModel.InspectorSourceReveal)) _sourceWrapAnchor = null;
        if (name == nameof(MainWindowViewModel.InspectorFileLines))
        {
            RetireInspectorSourceSyntax();
            if (!KeepPreviewFindForObservedAppend()) ClearPreviewFind();
            if (_sourceSelection is { } selection &&
                !ReferenceEquals(selection.Text, _workspace?.InspectorSelectableSource)) ClearSourceSelection();
        }
        if (CurrentSourceViewport() is not { } current || !ReferenceEquals(_sourceViewportFile, current.File) ||
            !MainWindowViewModel.SameSourceViewport(_sourceViewportOwner, current.Key))
            ClearActiveSourceViewport();
        ScheduleSourceViewportRestore();
        RefreshInspectorSourceWrap();
        RefreshInspectorSourceSyntax();
    }

    private (MainWindowViewModel.FileViewportKey Key, InlineFileReference File)? CurrentSourceViewport()
    {
        if (_workspace is not { IsStaticPreview: false, IsFilesTab: true, IsRightPanelOpen: true, IsFileViewerVisible: true,
            IsInspectorTextEditing: false, InspectorSourceViewportReady: true, ActiveInspectorFile: { } file,
            InspectorSourceViewportProjectId: { } projectId } vm || string.IsNullOrWhiteSpace(vm.InspectorViewportCheckout)) return null;
        return (new(vm.ActiveThread?.ThreadId, projectId, vm.InspectorViewportCheckout, file.FullPath), file);
    }

    private void ScheduleSourceViewportRestore()
    {
        if (CurrentSourceViewport() is not { } current) return;
        var reveal = SourceRevealFor(current);
        if (ReferenceEquals(_sourceViewportFile, current.File) &&
            MainWindowViewModel.SameSourceViewport(_sourceViewportOwner, current.Key) &&
            (reveal is null || ReferenceEquals(_appliedSourceReveal, reveal))) return;
        if (_sourceViewportPending && ReferenceEquals(_pendingSourceReveal, reveal)) return;
        _pendingSourceReveal = reveal;
        _sourceViewportPending = true;
        Dispatcher.UIThread.Post(TryRestoreInspectorSourceViewport, DispatcherPriority.Loaded);
    }

    private MainWindowViewModel.InspectorSourceRevealRequest? SourceRevealFor(
        (MainWindowViewModel.FileViewportKey Key, InlineFileReference File) current) =>
        _workspace?.InspectorSourceReveal is { } reveal && ReferenceEquals(reveal.File, current.File) &&
        MainWindowViewModel.SameSourceViewport(reveal.Key, current.Key) ? reveal : null;

    private void TryRestoreInspectorSourceViewport()
    {
        if (!_sourceViewportPending || !this.IsAttachedToVisualTree()) return;
        if (CurrentSourceViewport() is not { } current ||
            (_pendingSourceReveal is { } pending && !ReferenceEquals(pending, SourceRevealFor(current))))
        {
            _sourceViewportPending = false;
            _pendingSourceReveal = null;
            return;
        }
        if (!InspectorFileViewport.IsEffectivelyVisible || !FileLines.IsEffectivelyVisible ||
            InspectorFileViewport.Viewport.Height <= 0 || _workspace is not { } vm) return;
        // Use the current accepted request even when a normal initial layout
        // was pending before the explicit user open event was published.
        var reveal = SourceRevealFor(current);
        var lines = vm.InspectorFileLines;
        if (lines.Count > 0 && (FileLines.ContainerFromIndex(0) is not Control first ||
            first.DataContext is not InspectorFileLine firstLine || firstLine != lines[0] || first.Bounds.Height <= 0)) return;

        var index = -1;
        if (!string.IsNullOrEmpty(current.File.LineRange))
            for (var i = 0; i < lines.Count; i++)
                if (lines[i].IsTarget) { index = i; break; }

        if (index >= 0)
        {
            if (!FileLines.IsArrangeValid || FileLines.ContainerFromIndex(index) is not Control target ||
                !target.IsArrangeValid || target.DataContext is not InspectorFileLine rendered || rendered != lines[index] || target.Bounds.Height <= 0 ||
                FileLines.GetVisualAncestors().OfType<ScrollContentPresenter>().FirstOrDefault(p =>
                    ReferenceEquals(p.TemplatedParent, InspectorFileViewport)) is not { IsArrangeValid: true } presenter ||
                presenter.Bounds.Height <= 0 || target.TranslatePoint(new Point(0, target.Bounds.Height / 2), presenter) is not { } midpoint ||
                !double.IsFinite(midpoint.Y)) return;

            // The matched row can be arranged before ScrollViewer receives the
            // new extent. Do not finalize a reveal against the previous file.
            var extent = InspectorFileViewport.Extent.Height;
            if (extent + 1 < FileLines.Bounds.Height) return;
            var maximum = Math.Max(0, extent - InspectorFileViewport.Viewport.Height);
            if (maximum == 0 && (midpoint.Y < 0 || midpoint.Y > presenter.Bounds.Height)) return;
            var oldOffset = InspectorFileViewport.Offset;
            var centered = oldOffset.Y + midpoint.Y - presenter.Bounds.Height / 2;
            InspectorFileViewport.Offset = new Vector(oldOffset.X, Math.Clamp(centered, 0, maximum));
        }
        else
        {
            var saved = string.IsNullOrEmpty(current.File.LineRange) ? vm.GetSourceViewport(current.Key) : 0;
            var maximum = Math.Max(0, InspectorFileViewport.Extent.Height - InspectorFileViewport.Viewport.Height);
            if (saved > 0 && maximum == 0) return;
            var y = Math.Clamp(saved, 0, maximum);
            InspectorFileViewport.Offset = new Vector(InspectorFileViewport.Offset.X, y);
        }
        _sourceViewportOwner = current.Key;
        _sourceViewportFile = current.File;
        _appliedSourceReveal = reveal;
        _pendingSourceReveal = null;
        _sourceViewportPending = false;
    }
}
