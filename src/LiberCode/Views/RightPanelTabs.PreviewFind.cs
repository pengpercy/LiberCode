using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record PreviewFindOwner(MainWindowViewModel.FileViewportKey Key, InlineFileReference File,
        string Source, FindTextBlock Anchor, int AnchorNumber);

    private PreviewFindOwner? _previewFindOwner;
    private FindTextBlock? _previewFindHit;
    private RenderedMarkdownMatch? _previewMatch;
    private int _previewReveal;
    private sealed record PendingPreviewFindAppend(PreviewFindOwner Previous, MainWindowViewModel Workspace,
        string Source, int AnchorNumber);
    private PendingPreviewFindAppend? _previewFindAppend;
    private bool _previewAppendReveal;
    private int _previewAppendStep;

    private void WirePreviewFind()
    {
        // Reset before the next key arrives, even when TextChanged is still queued.
        InspectorSourceFind.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) UpdatePreviewFind();
        };
        InspectorSourceFindCase.IsCheckedChanged += (_, _) => UpdatePreviewFind();
        InspectorSourceFindPrevious.Click += (_, _) => StepPreviewFind(-1);
        InspectorSourceFindNext.Click += (_, _) => StepPreviewFind(1);
        InspectorSourceFindBar.AddHandler(KeyDownEvent, PreviewFindKey, RoutingStrategies.Tunnel);
        FileLines.DetachedFromVisualTree += (_, _) => ClearPreviewFind();
        FileLines.LayoutUpdated += (_, _) => CompletePreviewFindAppend();
        InspectorFileViewport.AddHandler(PointerWheelChangedEvent, (_, _) => SupersedePreviewFindReveal(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorFileViewport.AddHandler(PointerPressedEvent, (_, _) => SupersedePreviewFindReveal(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void SupersedePreviewFindReveal()
    {
        ++_previewReveal;
        _previewAppendReveal = false;
    }

    private bool OwnsPreviewFind(PreviewFindOwner owner) =>
        ReferenceEquals(owner, _previewFindOwner) && CurrentSourceViewport() is { } current &&
        MainWindowViewModel.SameSourceViewport(owner.Key, current.Key) && ReferenceEquals(owner.File, current.File) &&
        ReferenceEquals(owner.Source, _workspace?.InspectorSelectableSource) &&
        owner.Anchor.IsEffectivelyVisible && FileLines.IsVisualAncestorOf(owner.Anchor);

    // Only the synchronous receipt of a same-owner accepted append may
    // preserve an already focused Find. No stale row can be searched while
    // the new binding/layout is pending; the actual field stays untouched.
    private bool KeepPreviewFindForObservedAppend()
    {
        if (_previewFindOwner is not { } owner || _workspace is not { } workspace ||
            CurrentSourceViewport() is not { } current ||
            !MainWindowViewModel.SameSourceViewport(owner.Key, current.Key) ||
            !ReferenceEquals(current.File, owner.File) || !InspectorSourceFind.IsFocused ||
            !InspectorSourceFindBar.IsEffectivelyVisible ||
            workspace.InspectorSelectableSource is not { } source ||
            !workspace.IsPublishingObservedSourceAppend(owner.File, _previewFindAppend?.Source ?? owner.Source, source))
            return false;
        var number = _previewFindAppend?.AnchorNumber ?? owner.AnchorNumber;
        if (number <= 0) return false;
        if (_previewFindAppend is null)
        {
            _previewAppendStep = 0;
            _previewAppendReveal = false;
        }
        _previewFindAppend = new(owner, workspace, source, number);
        ++_previewReveal;
        _previewFindHit?.MarkPreviewSpan(null);
        _previewFindHit = null;
        InspectorSourceFindStatus.Text = "";
        InspectorSourceFindCount.Text = "";
        AutomationProperties.SetName(InspectorSourceFindCount, "");
        SetPreviewFindNavigation(false);
        Dispatcher.UIThread.Post(CompletePreviewFindAppend, DispatcherPriority.Loaded);
        return true;
    }

    private bool OwnsPendingPreviewFindAppend(PendingPreviewFindAppend pending) =>
        ReferenceEquals(_previewFindAppend, pending) && ReferenceEquals(_previewFindOwner, pending.Previous) &&
        ReferenceEquals(_workspace, pending.Workspace) && ReferenceEquals(DataContext, pending.Workspace) &&
        ReferenceEquals(pending.Workspace.InspectorSelectableSource, pending.Source) &&
        CurrentSourceViewport() is { } current &&
        MainWindowViewModel.SameSourceViewport(pending.Previous.Key, current.Key) &&
        ReferenceEquals(pending.Previous.File, current.File) &&
        InspectorSourceFind.IsFocused && InspectorSourceFindBar.IsEffectivelyVisible && FileLines.IsEffectivelyVisible;

    private void CompletePreviewFindAppend()
    {
        if (_previewFindAppend is not { } pending) return;
        if (!OwnsPendingPreviewFindAppend(pending)) { ClearPreviewFind(); return; }
        var expected = pending.Workspace.InspectorFileLines.Where(line => line.Number > 0).ToArray();
        var rows = FileLines.GetVisualDescendants().OfType<FindTextBlock>()
            .Where(row => row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: > 0 })
            .ToArray();
        if (rows.Length != expected.Length || rows.Any(row => !row.IsArrangeValid ||
                row.DataContext is not InspectorFileLine line || row.Text != line.Text) ||
            !rows.Select(row => (InspectorFileLine)row.DataContext!).SequenceEqual(expected))
            return;
        var anchor = rows.SingleOrDefault(row => row.DataContext is InspectorFileLine line && line.Number == pending.AnchorNumber);
        if (anchor is null) { ClearPreviewFind(); return; }
        if (!OwnsPendingPreviewFindAppend(pending)) { ClearPreviewFind(); return; }
        var step = _previewAppendStep;
        var interactive = _previewAppendReveal;
        _previewFindAppend = null;
        _previewAppendStep = 0;
        _previewAppendReveal = false;
        _previewFindOwner = pending.Previous with { Source = pending.Source, Anchor = anchor };
        UpdatePreviewFind(step, keepMatch: true, reveal: interactive);
    }

    private bool TryFocusPreviewFind(Visual focused)
    {
        if (_previewFindAppend is { } pending && ReferenceEquals(focused, InspectorSourceFind) &&
            OwnsPendingPreviewFindAppend(pending))
        {
            InspectorSourceFind.SelectAll();
            return true;
        }
        if (focused is FindTextBlock { IsFocused: true, IsEffectivelyVisible: true,
                DataContext: InspectorFileLine { Number: > 0 } line } row && FileLines.IsVisualAncestorOf(row) &&
            CurrentSourceViewport() is { } current && PreviewFileFormat.Classify(current.File.FullPath) == PreviewFileKind.Text &&
            _workspace is { IsImportedPreview: false, InspectorSelectableSource: { } source })
        {
            if (_previewFindOwner is { } previous && !OwnsPreviewFind(previous)) ClearPreviewFind();
            _previewFindOwner = new(current.Key, current.File, source, row, line.Number);
        }
        else if (!InspectorSourceFindBar.IsVisualAncestorOf(focused) ||
                 _previewFindOwner is not { } owner || !OwnsPreviewFind(owner)) return false;

        InspectorSourceFindBar.IsVisible = true;
        if (!InspectorSourceFind.Focus())
        {
            ClearPreviewFind();
            return false;
        }
        InspectorSourceFind.SelectAll();
        return true;
    }

    private void PreviewFindKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || _previewFindOwner is not { } owner) return;
        if (_previewFindAppend is { } pending)
        {
            if (!OwnsPendingPreviewFindAppend(pending)) { ClearPreviewFind(); return; }
            if ((args.Key is Key.Enter or Key.Escape) &&
                InspectorSourceFind.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
                return;
            if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
            {
                args.Handled = true;
                ClearPreviewFind();
            }
            else if (args.Key == Key.Enter && args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                args.Handled = true;
                _previewAppendReveal = true;
                _previewAppendStep = Math.Clamp(_previewAppendStep + (args.KeyModifiers == KeyModifiers.Shift ? -1 : 1), -200, 200);
            }
            return;
        }
        if (!OwnsPreviewFind(owner)) { ClearPreviewFind(); return; }
        if ((args.Key is Key.Enter or Key.Escape) &&
            InspectorSourceFind.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
            return;
        if (InspectorSourceFind.IsFocused && args.Key == Key.Enter &&
            args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            args.Handled = true;
            UpdatePreviewFind(args.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
            return;
        }
        var target = _previewFindHit ?? owner.Anchor;
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
        {
            args.Handled = true;
            ClearPreviewFind();
            if (target.IsEffectivelyVisible && FileLines.IsVisualAncestorOf(target)) target.Focus();
        }
        else if ((InspectorSourceFindCase.IsFocused || InspectorSourceFindPrevious.IsFocused ||
                  InspectorSourceFindNext.IsFocused) && args.Key == Key.A &&
                 args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            // Restore actual row ownership. Subsequent Copy still goes through the normal
            // visit, selection and on-disk snapshot guards. Never intercept a text box here.
            args.Handled = true;
            if (target.Focus() && target.IsFocused && FileLines.IsVisualAncestorOf(target) && OwnsPreviewFind(owner))
                SelectWholeSource(target, owner.File, owner.Source);
        }
    }

    private void StepPreviewFind(int step)
    {
        if (_previewFindAppend is not null || _previewMatch is null ||
            _previewFindOwner is not { } owner || !OwnsPreviewFind(owner) ||
            !InspectorSourceFindBar.IsEffectivelyVisible ||
            !InspectorSourceFindPrevious.IsEffectivelyEnabled || !InspectorSourceFindNext.IsEffectivelyEnabled ||
            InspectorSourceFind.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
            return;

        // A physical navigation button may take focus from the editor.
        // Restore the actual query field before revealing, but a synchronous
        // focus change can retire the owner or publish a different query.
        var revision = _previewReveal;
        if (!InspectorSourceFind.Focus() || !InspectorSourceFind.IsFocused ||
            revision != _previewReveal || _previewFindAppend is not null || !OwnsPreviewFind(owner))
            return;
        UpdatePreviewFind(step);
    }

    private void SetPreviewFindNavigation(bool canStep)
    {
        InspectorSourceFindPrevious.IsEnabled = canStep;
        InspectorSourceFindNext.IsEnabled = canStep;
    }

    private void UpdatePreviewFind(int step = 0, bool keepMatch = false, bool reveal = true)
    {
        if (_previewFindAppend is { } pending)
        {
            if (!OwnsPendingPreviewFindAppend(pending)) { ClearPreviewFind(); return; }
            // A real edit wins; use the latest actual text/case only after
            // the replacement rows are mounted, never replay a saved query.
            _previewMatch = null;
            _previewAppendStep = 0;
            _previewAppendReveal = true;
            ++_previewReveal;
            return;
        }
        if (_previewFindOwner is not { } owner) return;
        if (!OwnsPreviewFind(owner)) { ClearPreviewFind(); return; }
        var revision = ++_previewReveal;
        _previewFindHit?.MarkPreviewSpan(null);
        _previewFindHit = null;
        var query = InspectorSourceFind.Text ?? "";
        if (step == 0 && !keepMatch) _previewMatch = null;
        if (string.IsNullOrEmpty(query))
        {
            ClearPreviewFindCount();
            return;
        }

        // Only the already mounted numbered rows, never the path, truncation notice,
        // retained tail or a new file read. Source matching is literal, not chat folding.
        var comparison = InspectorSourceFindCase.IsChecked == true ?
            StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var rows = FileLines.GetVisualDescendants().OfType<FindTextBlock>()
            .Where(item => item.IsEffectivelyVisible && item.DataContext is InspectorFileLine { Number: > 0 } sourceLine &&
                item.Text == sourceLine.Text).ToArray();
        // Keep only one count per mounted row, not an object for every hit in a long line.
        var counts = rows.Select(item => Offsets(item.Text!).Count()).ToArray();
        _previewMatch = RenderedMarkdownMatch.Resolve(counts, _previewMatch, step);
        if (_previewMatch is not { } hit)
        {
            ClearPreviewFindCount();
            InspectorSourceFindStatus.Text = UiText.T("无匹配项");
            return;
        }
        var row = rows[hit.Row];
        var line = (InspectorFileLine)row.DataContext!;
        var offset = Offsets(line.Text).ElementAt(hit.Occurrence);
        _previewFindHit = row;
        row.MarkPreviewSpan(query, offset);
        SetPreviewFindNavigation(true);
        InspectorSourceFindStatus.Text = $"L{line.Number}";
        InspectorSourceFindCount.Text = $"{hit.Index + 1}/{hit.Total}";
        AutomationProperties.SetName(InspectorSourceFindCount,
            string.Format(UiText.T("第 {0} 个匹配项，共 {1} 个"), hit.Index + 1, hit.Total));
        if (!reveal) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision == _previewReveal && OwnsPreviewFind(owner) && InspectorSourceFindBar.IsKeyboardFocusWithin &&
                row.IsEffectivelyVisible && FileLines.IsVisualAncestorOf(row) && ReferenceEquals(row.DataContext, line) &&
                row.Text == line.Text && row.ActiveFindOffset == offset)
                row.BringIntoView(row.BoundsForOffset(offset));
        }, DispatcherPriority.Loaded);

        IEnumerable<int> Offsets(string text)
        {
            for (var start = 0; start <= text.Length - query.Length;)
            {
                var index = text.IndexOf(query, start, comparison);
                if (index < 0) yield break;
                yield return index;
                start = index + query.Length;
            }
        }
    }

    private void ClearPreviewFindCount()
    {
        _previewMatch = null;
        SetPreviewFindNavigation(false);
        InspectorSourceFindStatus.Text = "";
        InspectorSourceFindCount.Text = "";
        AutomationProperties.SetName(InspectorSourceFindCount, "");
    }

    private void ClearPreviewFind()
    {
        _previewFindAppend = null;
        _previewAppendStep = 0;
        _previewAppendReveal = false;
        if (_previewFindOwner is null) return;
        ++_previewReveal;
        _previewFindOwner = null;
        _previewFindHit?.MarkPreviewSpan(null);
        _previewFindHit = null;
        InspectorSourceFindBar.IsVisible = false;
        InspectorSourceFind.Text = "";
        InspectorSourceFindCase.IsChecked = false;
        ClearPreviewFindCount();
    }
}
