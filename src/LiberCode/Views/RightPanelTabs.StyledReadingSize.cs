using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private const double StyledReadingDefaultFontSize = 12;
    private sealed record StyledReadingOwner(MainWindowViewModel Workspace,
        MainWindowViewModel.InspectorFileReveal Scope, StyledTextDocument Document, Window Window);
    private StyledReadingOwner? _styledReadingOwner;
    private int _styledReadingPercent = 100;
    private Visual[] _styledReadingVisibilityAncestors = [];
    private long _styledReadingGeneration;

    private void WireInspectorStyledReadingSize()
    {
        InspectorStyledPreview.PropertyChanged += (_, change) =>
        {
            if (change.Property == InspectorStyledTextBlock.DocumentProperty)
                RefreshAndQueueStyledReadingSize();
        };
        InspectorStyledPreview.AttachedToVisualTree += (_, _) => StartStyledReadingVisibilityWatch();
        InspectorStyledPreview.DetachedFromVisualTree += (_, _) => StopStyledReadingVisibilityWatch();
        AttachedToVisualTree += (_, _) => StartStyledReadingVisibilityWatch();
        DetachedFromVisualTree += (_, _) => StopStyledReadingVisibilityWatch();
        DataContextChanged += (_, _) => RefreshAndQueueStyledReadingSize();
    }

    private void StartStyledReadingVisibilityWatch()
    {
        StopStyledReadingVisibilityWatch();
        if (!this.IsAttachedToVisualTree() || !InspectorStyledPreview.IsAttachedToVisualTree()) return;
        var ancestors = InspectorStyledPreview.GetVisualAncestors().Prepend(InspectorStyledPreview).Distinct().ToArray();
        if (!ancestors.Contains(this)) return;
        _styledReadingVisibilityAncestors = ancestors;
        foreach (var visual in ancestors) visual.PropertyChanged += StyledReadingVisibilityChanged;
        RefreshAndQueueStyledReadingSize();
    }

    private void StopStyledReadingVisibilityWatch()
    {
        ++_styledReadingGeneration;
        foreach (var visual in _styledReadingVisibilityAncestors) visual.PropertyChanged -= StyledReadingVisibilityChanged;
        _styledReadingVisibilityAncestors = [];
        RetireStyledReadingSize();
    }

    private void StyledReadingVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property != Visual.IsVisibleProperty || sender is not Visual visual ||
            !_styledReadingVisibilityAncestors.Contains(visual)) return;
        if (!visual.IsVisible) { ++_styledReadingGeneration; RetireStyledReadingSize(); }
        else RefreshAndQueueStyledReadingSize();
    }

    private StyledReadingOwner? CaptureStyledReadingOwner()
    {
        if (_workspace is not { IsImportedPreview: false, IsViewingNativeAgent: false,
                IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false,
                InspectorStyledDocument: { Runs.Count: > 0 } doc } vm ||
            !ReferenceEquals(DataContext, vm) || vm.CaptureInspectorFileReveal() is not { } scope ||
            PreviewFileFormat.LiteralKind(scope.Path) is not (PreviewFileKind.Docx or PreviewFileKind.Rtf) ||
            !ReferenceEquals(InspectorStyledPreview.Document, doc) ||
            _styledReadingVisibilityAncestors.Length == 0 || _styledReadingVisibilityAncestors.Any(visual => !visual.IsVisible) ||
            !this.IsAttachedToVisualTree() || !InspectorStyledPreview.IsAttachedToVisualTree() ||
            !InspectorStyledPreview.IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not Window { IsVisible: true } window ||
            !ReferenceEquals(TopLevel.GetTopLevel(InspectorStyledPreview), window)) return null;
        // CaptureInspectorFileReveal only resolves the existing path lexically.
        // No file verification, re-open, or decoding is part of this view-only control.
        return new(vm, scope, doc, window);
    }

    private static bool SameStyledReadingOwner(StyledReadingOwner first, StyledReadingOwner second) =>
        ReferenceEquals(first.Workspace, second.Workspace) && ReferenceEquals(first.Window, second.Window) &&
        ReferenceEquals(first.Document, second.Document) &&
        ReferenceEquals(first.Scope.File, second.Scope.File) && ReferenceEquals(first.Scope.Project, second.Scope.Project) &&
        first.Scope.Context == second.Scope.Context && first.Scope.Visit == second.Scope.Visit &&
        first.Scope.Navigation == second.Scope.Navigation && first.Scope.ViewEpoch == second.Scope.ViewEpoch &&
        first.Scope.Root == second.Scope.Root && first.Scope.Path == second.Scope.Path;

    private void ObserveInspectorStyledReadingSize(string? property)
    {
        if (property is null or nameof(MainWindowViewModel.ActiveInspectorFile)
            or nameof(MainWindowViewModel.InspectorStyledDocument) or nameof(MainWindowViewModel.HasInspectorStyledDocument)
            or nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject)
            or nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.IsViewingNativeAgent)
            or nameof(MainWindowViewModel.ActiveRightPanelTab) or nameof(MainWindowViewModel.IsFilesTab)
            or nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.IsFileViewerVisible)
            or nameof(MainWindowViewModel.IsInspectorTextEditing) or nameof(MainWindowViewModel.IsOverlayOpen)
            or nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsModelPickerOpen))
            RefreshAndQueueStyledReadingSize();
        else if (_styledReadingOwner is { } owner &&
            (CaptureStyledReadingOwner() is not { } current || !SameStyledReadingOwner(owner, current)))
            RefreshAndQueueStyledReadingSize();
    }

    private void RefreshAndQueueStyledReadingSize()
    {
        RefreshStyledReadingSize();
        var generation = ++_styledReadingGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation == _styledReadingGeneration && _styledReadingVisibilityAncestors.Length != 0)
                RefreshStyledReadingSize();
        }, DispatcherPriority.Loaded);
    }

    private void RefreshStyledReadingSize()
    {
        var current = CaptureStyledReadingOwner();
        if (current is null || (_styledReadingOwner is { } owner && !SameStyledReadingOwner(owner, current)))
            RetireStyledReadingSize();
        if (current is null || _styledReadingOwner is not null) return;
        _styledReadingOwner = current;
        InspectorStyledReadingToolbar.IsEnabled = InspectorStyledReadingToolbar.IsVisible = true;
        ApplyStyledReadingSize();
    }

    private void RetireStyledReadingSize()
    {
        _styledReadingOwner = null;
        InspectorStyledReadingToolbar.IsEnabled = InspectorStyledReadingToolbar.IsVisible = false;
        _styledReadingPercent = 100;
        ApplyStyledReadingSize();
    }

    private void ApplyStyledReadingSize()
    {
        InspectorStyledPreview.FontSize = StyledReadingDefaultFontSize * _styledReadingPercent / 100;
        InspectorStyledReadingPercent.Text = FormattableString.Invariant($"{_styledReadingPercent}%");
        InspectorStyledReadingDecrease.IsEnabled = _styledReadingPercent > 50;
        InspectorStyledReadingIncrease.IsEnabled = _styledReadingPercent < 200;
        InspectorStyledReadingReset.IsEnabled = _styledReadingPercent != 100;
    }

    private void KeepStyledReadingSelection(object? sender, FocusChangingEventArgs args)
    {
        // Pointer sizing must not steal an existing native text selection.
        // Tab/keyboard focus remains available for the accessible toolbar.
        if (args.NavigationMethod == NavigationMethod.Pointer && sender is Button button &&
            ReferenceEquals(args.NewFocusedElement, button) &&
            ReferenceEquals(args.OldFocusedElement, InspectorStyledPreview) && InspectorStyledPreview.CanCopy &&
            InspectorStyledReadingToolbar.IsVisualAncestorOf(button) &&
            _styledReadingOwner is { } owner && CaptureStyledReadingOwner() is { } current &&
            SameStyledReadingOwner(owner, current)) args.TryCancel();
    }

    private void ChangeInspectorStyledReadingSize(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button ||
            !ReferenceEquals(args.Source, button) || !InspectorStyledReadingToolbar.IsVisualAncestorOf(button) ||
            _styledReadingOwner is not { } owner || CaptureStyledReadingOwner() is not { } current ||
            !SameStyledReadingOwner(owner, current) || !ReferenceEquals(TopLevel.GetTopLevel(button), owner.Window)) return;
        if (ReferenceEquals(button, InspectorStyledReadingDecrease)) _styledReadingPercent = Math.Max(50, _styledReadingPercent - 25);
        else if (ReferenceEquals(button, InspectorStyledReadingIncrease)) _styledReadingPercent = Math.Min(200, _styledReadingPercent + 25);
        else if (ReferenceEquals(button, InspectorStyledReadingReset)) _styledReadingPercent = 100;
        else return;
        ApplyStyledReadingSize();
    }
}
