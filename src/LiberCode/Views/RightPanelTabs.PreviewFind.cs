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
        string Source, FindTextBlock Anchor);

    private PreviewFindOwner? _previewFindOwner;
    private FindTextBlock? _previewFindHit;
    private RenderedMarkdownMatch? _previewMatch;
    private int _previewReveal;

    private void WirePreviewFind()
    {
        // Reset before the next key arrives, even when TextChanged is still queued.
        InspectorSourceFind.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) UpdatePreviewFind();
        };
        InspectorSourceFindCase.IsCheckedChanged += (_, _) => UpdatePreviewFind();
        InspectorSourceFindBar.AddHandler(KeyDownEvent, PreviewFindKey, RoutingStrategies.Tunnel);
        FileLines.DetachedFromVisualTree += (_, _) => ClearPreviewFind();
        InspectorFileViewport.AddHandler(PointerWheelChangedEvent, (_, _) => ++_previewReveal,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorFileViewport.AddHandler(PointerPressedEvent, (_, _) => ++_previewReveal,
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private bool OwnsPreviewFind(PreviewFindOwner owner) =>
        ReferenceEquals(owner, _previewFindOwner) && CurrentSourceViewport() is { } current &&
        MainWindowViewModel.SameSourceViewport(owner.Key, current.Key) && ReferenceEquals(owner.File, current.File) &&
        ReferenceEquals(owner.Source, _workspace?.InspectorSelectableSource) &&
        owner.Anchor.IsEffectivelyVisible && FileLines.IsVisualAncestorOf(owner.Anchor);

    private bool TryFocusPreviewFind(Visual focused)
    {
        if (focused is FindTextBlock { IsFocused: true, IsEffectivelyVisible: true,
                DataContext: InspectorFileLine { Number: > 0 } } row && FileLines.IsVisualAncestorOf(row) &&
            CurrentSourceViewport() is { } current && PreviewFileFormat.Classify(current.File.FullPath) == PreviewFileKind.Text &&
            _workspace is { IsImportedPreview: false, InspectorSelectableSource: { } source })
        {
            if (_previewFindOwner is { } previous && !OwnsPreviewFind(previous)) ClearPreviewFind();
            _previewFindOwner = new(current.Key, current.File, source, row);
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
        else if (InspectorSourceFindCase.IsFocused && args.Key == Key.A &&
                 args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            // Restore actual row ownership. Subsequent Copy still goes through the normal
            // visit, selection and on-disk snapshot guards. Never intercept a text box here.
            args.Handled = true;
            if (target.Focus() && target.IsFocused && FileLines.IsVisualAncestorOf(target) && OwnsPreviewFind(owner))
                SelectWholeSource(target, owner.File, owner.Source);
        }
    }

    private void UpdatePreviewFind(int step = 0)
    {
        if (_previewFindOwner is not { } owner) return;
        if (!OwnsPreviewFind(owner)) { ClearPreviewFind(); return; }
        var revision = ++_previewReveal;
        _previewFindHit?.MarkPreviewSpan(null);
        _previewFindHit = null;
        var query = InspectorSourceFind.Text ?? "";
        if (step == 0) _previewMatch = null;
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
        InspectorSourceFindStatus.Text = $"L{line.Number}";
        InspectorSourceFindCount.Text = $"{hit.Index + 1}/{hit.Total}";
        AutomationProperties.SetName(InspectorSourceFindCount,
            string.Format(UiText.T("第 {0} 个匹配项，共 {1} 个"), hit.Index + 1, hit.Total));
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
        InspectorSourceFindStatus.Text = "";
        InspectorSourceFindCount.Text = "";
        AutomationProperties.SetName(InspectorSourceFindCount, "");
    }

    private void ClearPreviewFind()
    {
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
