using Avalonia;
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
    private int _previewReveal;

    private void WirePreviewFind()
    {
        InspectorSourceFind.TextChanged += (_, _) => UpdatePreviewFind();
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
        if (args.Handled || _previewFindOwner is not { } owner || !OwnsPreviewFind(owner)) return;
        var target = _previewFindHit ?? owner.Anchor;
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
        {
            if (InspectorSourceFind.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
                return;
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

    private void UpdatePreviewFind()
    {
        if (_previewFindOwner is not { } owner) return;
        if (!OwnsPreviewFind(owner)) { ClearPreviewFind(); return; }
        var revision = ++_previewReveal;
        _previewFindHit?.MarkPreviewSpan(null);
        _previewFindHit = null;
        var query = InspectorSourceFind.Text;
        InspectorSourceFindStatus.Text = "";
        if (string.IsNullOrEmpty(query)) return;

        // Only the already mounted numbered rows, never the path, truncation notice,
        // retained tail or a new file read. Source matching is literal, not chat folding.
        var comparison = InspectorSourceFindCase.IsChecked == true ?
            StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var row in FileLines.GetVisualDescendants().OfType<FindTextBlock>())
        {
            if (!row.IsEffectivelyVisible || row.DataContext is not InspectorFileLine { Number: > 0 } line ||
                row.Text != line.Text) continue;
            var offset = line.Text.IndexOf(query, comparison);
            if (offset < 0) continue;
            _previewFindHit = row;
            row.MarkPreviewSpan(query, offset);
            InspectorSourceFindStatus.Text = $"L{line.Number}";
            Dispatcher.UIThread.Post(() =>
            {
                if (revision == _previewReveal && OwnsPreviewFind(owner) && InspectorSourceFindBar.IsKeyboardFocusWithin &&
                    row.IsEffectivelyVisible && FileLines.IsVisualAncestorOf(row) && ReferenceEquals(row.DataContext, line))
                    row.BringIntoView(row.BoundsForOffset(offset));
            }, DispatcherPriority.Loaded);
            return;
        }
        InspectorSourceFindStatus.Text = UiText.T("无匹配项");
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
        InspectorSourceFindStatus.Text = "";
    }
}
