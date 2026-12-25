using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Preview;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private RenderedMarkdownMatch? _markdownMatch;
    private FindTextBlock? _markedMarkdownRow;
    private int _markdownFindRevision;

    private void WireRenderedMarkdownFind()
    {
        InspectorMarkdownHost.PropertyChanged += (_, change) =>
        {
            if (change.Property != Decorator.ChildProperty || !InspectorMarkdownFindBar.IsVisible) return;
            // Reload replaces the body, not the editing visit. Leaving the preview removes it.
            if (InspectorMarkdownHost.Child is MarkdownBody body) UpdateRenderedMarkdownFind(body);
            else ClearRenderedMarkdownFind();
        };
        InspectorMarkdownFind.TextChanged += (_, _) =>
        {
            if (!InspectorMarkdownFindBar.IsVisible || InspectorMarkdownHost.Child is not MarkdownBody body) return;
            _markdownMatch = null;
            UpdateRenderedMarkdownFind(body);
        };
        InspectorMarkdownFindPrevious.Click += (_, _) => StepRenderedMarkdownFind(-1);
        InspectorMarkdownFindNext.Click += (_, _) => StepRenderedMarkdownFind(1);
        InspectorMarkdownFind.KeyDown += (_, args) =>
        {
            if (args.Handled || !InspectorMarkdownFindBar.IsEffectivelyVisible ||
                InspectorMarkdownHost.Child is not MarkdownBody body) return;
            // Candidate confirmation/cancellation belongs to the focused input
            // method, not rendered Find navigation or closing the query.
            if ((args.Key is Key.Enter or Key.Escape) &&
                InspectorMarkdownFind.GetVisualDescendants().OfType<TextPresenter>()
                    .Any(presenter => presenter.PreeditText is { Length: > 0 })) return;
            if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
            {
                args.Handled = true;
                ClearRenderedMarkdownFind();
                InspectorMarkdownPreviewToggle.Focus();
            }
            else if (args.Key == Key.Enter && args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                args.Handled = true;
                UpdateRenderedMarkdownFind(body, args.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
            }
        };
    }

    private void StepRenderedMarkdownFind(int step)
    {
        if (_markdownMatch is null ||
            _workspace is not { IsFilesTab: true, CanPreviewInspectorMarkdown: true } ||
            !InspectorMarkdownFindBar.IsEffectivelyVisible || !InspectorMarkdownHost.IsEffectivelyVisible ||
            InspectorMarkdownHost.Child is not MarkdownBody body ||
            !InspectorMarkdownFind.Focus() || !ReferenceEquals(InspectorMarkdownHost.Child, body))
            return;

        UpdateRenderedMarkdownFind(body, step);
    }

    private bool TryFocusRenderedMarkdownFind(Visual focused)
    {
        if (_workspace is not { IsFilesTab: true, CanPreviewInspectorMarkdown: true } ||
            !InspectorMarkdownHost.IsEffectivelyVisible || InspectorMarkdownHost.Child is not MarkdownBody ||
            !(InspectorMarkdownHost.IsVisualAncestorOf(focused) || focused == InspectorMarkdownPreviewToggle ||
              focused is Button { Name: "ReloadInspectorText" } || focused == InspectorMarkdownFind ||
              focused == InspectorMarkdownFindPrevious || focused == InspectorMarkdownFindNext ||
              InspectorMarkdownFind.IsVisualAncestorOf(focused))) return false;

        InspectorMarkdownFindBar.IsVisible = true;
        if (!InspectorMarkdownFind.Focus())
        {
            ClearRenderedMarkdownFind();
            return false;
        }
        InspectorMarkdownFind.SelectAll();
        return true;
    }

    private void UpdateRenderedMarkdownFind(MarkdownBody body, int step = 0)
    {
        var revision = ++_markdownFindRevision;
        _markedMarkdownRow?.MarkActiveFindOffset(null);
        _markedMarkdownRow = null;
        body.FindQuery = InspectorMarkdownFind.Text?.Trim();
        var rows = body.FindRows;
        _markdownMatch = string.IsNullOrEmpty(body.FindQuery) ? null :
            RenderedMarkdownMatch.Resolve(rows.Select(row => row.FindSpans().Length).ToArray(), _markdownMatch, step);
        SetRenderedMarkdownFindNavigation(_markdownMatch is not null);
        if (_markdownMatch is not { } hit)
        {
            InspectorMarkdownFindCount.Text = string.IsNullOrEmpty(body.FindQuery) ? "" : "0/0";
            return;
        }

        InspectorMarkdownFindCount.Text = $"{hit.Index + 1}/{hit.Total}";
        var row = rows[hit.Row];
        _markedMarkdownRow = row;
        var offset = row.FindSpans()[hit.Occurrence].Offset;
        row.MarkActiveFindOffset(offset);
        Dispatcher.UIThread.Post(() =>
        {
            if (revision == _markdownFindRevision && InspectorMarkdownFindBar.IsEffectivelyVisible &&
                ReferenceEquals(InspectorMarkdownHost.Child, body) && InspectorMarkdownHost.IsEffectivelyVisible &&
                body.IsVisualAncestorOf(row) && row.IsEffectivelyVisible && row.ActiveFindOffset == offset)
                row.BringIntoView(row.BoundsForOffset(offset));
        }, DispatcherPriority.Loaded);
    }

    private void ClearRenderedMarkdownFind()
    {
        ++_markdownFindRevision;
        _markedMarkdownRow?.MarkActiveFindOffset(null);
        _markedMarkdownRow = null;
        _markdownMatch = null;
        SetRenderedMarkdownFindNavigation(false);
        InspectorMarkdownFindBar.IsVisible = false;
        InspectorMarkdownFind.Text = "";
        InspectorMarkdownFindCount.Text = "";
        if (InspectorMarkdownHost.Child is MarkdownBody body) body.FindQuery = null;
    }

    private void SetRenderedMarkdownFindNavigation(bool canStep)
    {
        InspectorMarkdownFindPrevious.IsEnabled = canStep;
        InspectorMarkdownFindNext.IsEnabled = canStep;
    }
}
