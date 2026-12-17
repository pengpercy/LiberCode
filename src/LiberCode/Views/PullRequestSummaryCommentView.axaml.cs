using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Core.Integrations;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class PullRequestSummaryCommentView : UserControl
{
    private PullRequestCommentItem? _comment;
    private bool _expanded = true;
    private string? _excerpt;

    public PullRequestSummaryCommentView()
    {
        InitializeComponent();
        BindComment();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        BindComment();
    }

    private void BindComment()
    {
        if (PrSummaryCommentDisclosure is null || ExpandedComment is null) return;
        if (ReferenceEquals(_comment, DataContext)) return;
        _comment = DataContext as PullRequestCommentItem;
        _expanded = true;
        _excerpt = null;
        RefreshComment();
    }

    private void ToggleComment(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, PrSummaryCommentDisclosure) ||
            _comment is not { } owner || !ReferenceEquals(owner, DataContext)) return;
        _expanded = !_expanded;
        RefreshComment();
    }

    internal bool TryFocusCollapsedComment(PullRequestCommentItem comment)
    {
        if (_expanded || !IsEffectivelyVisible || !ReferenceEquals(_comment, comment) ||
            !ReferenceEquals(DataContext, comment) || !PrSummaryCommentDisclosure.IsEffectivelyVisible ||
            !PrSummaryCommentDisclosure.Focus(Avalonia.Input.NavigationMethod.Tab)) return false;
        PrSummaryCommentDisclosure.BringIntoView();
        return true;
    }

    private void RefreshComment()
    {
        if (_comment is not { } item)
        {
            ExpandedComment.Content = null;
            PrSummaryCommentDisclosure.IsEnabled = false;
            return;
        }
        // Supply the original record to the rich view only while expanded.
        // Collapsed excerpts are ordinary text and cannot resolve URLs or assets.
        ExpandedComment.Content = _expanded ? item : null;
        var excerpt = _expanded ? "" : (_excerpt ??= PullRequestCommentExcerpt.Create(item.Body));
        var label = _expanded ? UiText.T("收起") : excerpt.Length > 0 ? excerpt : UiText.T("展开");
        PrSummaryCommentDisclosure.Content = label;
        PrSummaryCommentDisclosure.IsEnabled = true;
        AutomationProperties.SetName(PrSummaryCommentDisclosure, label);
    }
}
