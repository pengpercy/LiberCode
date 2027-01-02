using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MarkdownSourceSearch? _sourceMatches;
    private int _sourceMatchIndex;
    private int? _sourceRevealSection;
    private int _sourceRevealRevision;
    private bool _sourceRevealPending;

    private IReadOnlyList<ReadOnlyMarkdownPreview>? MarkdownSourceSections =>
        _workspace is { CanPreviewLargeMarkdown: true } && InspectorReadOnlyMarkdown.IsEffectivelyVisible
            ? InspectorReadOnlyMarkdownRows.ItemsSource as IReadOnlyList<ReadOnlyMarkdownPreview> : null;

    private void WireMarkdownSourceFind()
    {
        var label = UiText.IsEnglish ? "Find in Markdown source" : "在 Markdown 源码中查找";
        InspectorMarkdownSourceFind.PlaceholderText = label;
        AutomationProperties.SetName(InspectorMarkdownSourceFind, label);
        AutomationProperties.SetName(InspectorMarkdownSourceFindButton, label);
        ToolTip.SetTip(InspectorMarkdownSourceFindButton, label);
        InspectorMarkdownSourceFindButton.Click += (_, _) => TryFocusMarkdownSourceFind(InspectorMarkdownSourceFindButton);
        InspectorMarkdownSourceFind.TextChanged += (_, _) => UpdateMarkdownSourceFind(0);
        InspectorMarkdownSourceFind.KeyDown += (_, args) =>
        {
            if (args.Handled || !InspectorMarkdownSourceBar.IsEffectivelyVisible) return;
            // Like rendered Markdown Find, the exact focused source query
            // leaves candidate confirmation/cancellation to the input method.
            // Do not consume the key or mutate the current preedit.
            if ((args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None ||
                 args.Key == Key.Enter && args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift) &&
                MarkdownSourceSections is not null &&
                InspectorMarkdownSourceFind is { IsFocused: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } query &&
                query.IsAttachedToVisualTree() && TopLevel.GetTopLevel(this) is { } host &&
                ReferenceEquals(host.FocusManager?.GetFocusedElement(), query) &&
                args.Source is Visual source &&
                (ReferenceEquals(source, query) || query.IsVisualAncestorOf(source)) &&
                query.GetVisualDescendants().OfType<TextPresenter>().Any(presenter =>
                    presenter.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(presenter), host) &&
                    presenter.PreeditText is { Length: > 0 }))
                return;
            if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
            {
                args.Handled = true;
                ClearMarkdownSourceFind();
                InspectorReadOnlyMarkdownViewport.Focus();
            }
            else if (args.Key == Key.Enter && args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                args.Handled = true;
                UpdateMarkdownSourceFind(args.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
            }
        };

        var viewport = InspectorReadOnlyMarkdownViewport;
        viewport.AddHandler(PointerWheelChangedEvent, (_, _) => CancelSourceReveal(), RoutingStrategies.Tunnel, handledEventsToo: true);
        viewport.AddHandler(PointerPressedEvent, (_, _) => CancelSourceReveal(), RoutingStrategies.Tunnel, handledEventsToo: true);
        viewport.AddHandler(KeyDownEvent, (_, _) => CancelSourceReveal(), RoutingStrategies.Tunnel, handledEventsToo: true);
        viewport.ScrollChanged += (_, change) =>
        {
            // A manual departure keeps the match, not a perpetual scroll lock.
            if (!_sourceRevealPending && _sourceRevealSection is { } active && change.OffsetDelta.Y != 0 &&
                change.ViewportDelta.X == 0 && (change.ExtentDelta.Y == 0 ||
                    InspectorReadOnlyMarkdownRows.ContainerFromIndex(active) is null)) CancelSourceReveal();
        };
        viewport.SizeChanged += (_, change) =>
        {
            if (Math.Abs(change.NewSize.Width - change.PreviousSize.Width) > 0.5 &&
                _sourceRevealSection is { } index && MarkdownSourceSections is { } sections)
                RevealMarkdownSection(sections, index);
        };
    }

    private bool TryFocusMarkdownSourceFind(Visual focused)
    {
        if (MarkdownSourceSections is null ||
            !(focused == InspectorMarkdownPreviewToggle || InspectorReadOnlyMarkdown.IsVisualAncestorOf(focused))) return false;
        InspectorMarkdownSourceBar.IsVisible = true;
        if (!InspectorMarkdownSourceFind.Focus())
        {
            ClearMarkdownSourceFind();
            return false;
        }
        InspectorMarkdownSourceFind.SelectAll();
        return true;
    }

    private void ClearMarkdownSourceFind()
    {
        CancelSourceReveal();
        _sourceMatches = null;
        InspectorMarkdownSourceBar.IsVisible = false;
        InspectorMarkdownSourceFind.Text = "";
        InspectorMarkdownSourceCount.Text = "";
        InspectorMarkdownSourceSnippet.Text = "";
    }

    private void UpdateMarkdownSourceFind(int step)
    {
        if (!InspectorMarkdownSourceBar.IsEffectivelyVisible || MarkdownSourceSections is not { } sections) return;
        CancelSourceReveal();
        var query = InspectorMarkdownSourceFind.Text;
        if (step == 0 || _sourceMatches is null)
        {
            _sourceMatches = MarkdownSourceSearch.Find(sections, query);
            _sourceMatchIndex = 0;
        }
        var total = _sourceMatches.Hits.Count;
        if (total == 0)
        {
            InspectorMarkdownSourceCount.Text = string.IsNullOrWhiteSpace(query) ? "" : "0/0";
            InspectorMarkdownSourceSnippet.Text = "";
            return;
        }
        _sourceMatchIndex = ThreadFindFeedback.Step(_sourceMatchIndex, total, step);
        var hit = _sourceMatches.Hits[_sourceMatchIndex];
        InspectorMarkdownSourceCount.Text = $"{_sourceMatchIndex + 1}/{total}" + (_sourceMatches.Truncated ? "+" : "");
        InspectorMarkdownSourceSnippet.Text = hit.Snippet;
        RevealMarkdownSection(sections, hit.Section);
    }

    private void CancelSourceReveal()
    {
        ++_sourceRevealRevision;
        _sourceRevealPending = false;
        _sourceRevealSection = null;
    }

    private void RevealMarkdownSection(IReadOnlyList<ReadOnlyMarkdownPreview> sections, int index)
    {
        var revision = ++_sourceRevealRevision;
        _sourceRevealSection = index;
        _sourceRevealPending = true;
        var rows = InspectorReadOnlyMarkdownRows;
        var viewport = InspectorReadOnlyMarkdownViewport;
        var attempts = 0;
        var settled = 0;
        Dispatcher.UIThread.Post(AfterLayout, DispatcherPriority.Loaded);

        void AfterLayout()
        {
            if (revision != _sourceRevealRevision) return;
            if (!InspectorMarkdownSourceBar.IsEffectivelyVisible || !ReferenceEquals(MarkdownSourceSections, sections))
            {
                CancelSourceReveal();
                return;
            }

            // ScrollIntoView estimates unmeasured sections. Do not trust the estimate,
            // a recycled container or the previous width's layout as a successful reveal.
            if (rows.ContainerFromIndex(index) is { IsArrangeValid: true, IsEffectivelyVisible: true } row &&
                ReferenceEquals(row.DataContext, sections[index]) && row.Bounds.Height > 0 &&
                row.TranslatePoint(default, viewport) is { } origin && viewport.Viewport.Height > 0)
            {
                if (origin.Y >= -1 && origin.Y < viewport.Viewport.Height - 8)
                {
                    if (++settled >= 2)
                    {
                        _sourceRevealPending = false;
                        return;
                    }
                }
                else
                {
                    settled = 0;
                    viewport.Offset = new Vector(viewport.Offset.X,
                        Math.Clamp(viewport.Offset.Y + origin.Y - 8, 0, viewport.ScrollBarMaximum.Y));
                }
            }
            else
            {
                settled = 0;
                rows.ScrollIntoView(index);
            }
            if (++attempts < 10)
                DispatcherTimer.RunOnce(AfterLayout, TimeSpan.FromMilliseconds(25), DispatcherPriority.Loaded);
            else CancelSourceReveal();
        }
    }
}
