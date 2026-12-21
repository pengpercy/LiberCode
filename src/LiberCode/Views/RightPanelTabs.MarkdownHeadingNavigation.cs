using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private const int MaximumMarkdownHeadingTargets = 64;
    private const int MaximumMarkdownHeadingLabel = 128;

    private sealed record MarkdownHeadingOwner(MainWindowViewModel Workspace, Window Window, MarkdownBody Body,
        InlineFileReference File, (CancellationToken Visit, long File) TaskScope, long Visit, string Source);
    private sealed record MarkdownHeadingTarget(FindTextBlock Row, string Label);
    private Flyout? _markdownHeadingFlyout;
    private long _markdownHeadingRevision;

    private MarkdownHeadingOwner? CurrentMarkdownHeadingOwner()
    {
        if (_workspace is not { ActiveInspectorFile: { } file, InspectorTaskScope: { } taskScope } workspace ||
            InspectorMarkdownHost.Child is not MarkdownBody body || TopLevel.GetTopLevel(this) is not Window window)
            return null;
        var owner = new MarkdownHeadingOwner(workspace, window, body, file, taskScope,
            workspace.ComposerDraftVisit, body.SourceText);
        return OwnsMarkdownHeadingOwner(owner) ? owner : null;
    }

    private bool OwnsMarkdownHeadingOwner(MarkdownHeadingOwner owner) =>
        ReferenceEquals(owner.Workspace, _workspace) && ReferenceEquals(DataContext, owner.Workspace) &&
        owner.Workspace is { IsRightPanelOpen: true, IsFilesTab: true, IsFileViewerVisible: true } &&
        InspectorMarkdownPreviewToggle.IsChecked == true && InspectorMarkdownHost.IsEffectivelyVisible &&
        ReferenceEquals(InspectorMarkdownHost.Child, owner.Body) && owner.Body.IsAttachedToVisualTree() &&
        owner.Window.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(owner.Body), owner.Window) &&
        ReferenceEquals(owner.Workspace.ActiveInspectorFile, owner.File) &&
        owner.Workspace.InspectorTaskScope == owner.TaskScope && !owner.TaskScope.Visit.IsCancellationRequested &&
        owner.Workspace.ComposerDraftVisit == owner.Visit &&
        owner.Body.SourceText == owner.Source && owner.Workspace.InspectorTextDraft == owner.Source;

    private static bool OwnsMarkdownHeadingRow(MarkdownHeadingOwner owner, FindTextBlock row) =>
        row.SelectionHeadingLevel is >= 1 and <= 6 && row.Focusable && row.IsEffectivelyVisible &&
        ReferenceEquals(row.SelectionOwner, owner.Body) && owner.Body.IsVisualAncestorOf(row);

    private static IEnumerable<MarkdownHeadingTarget> MarkdownHeadingTargets(MarkdownHeadingOwner owner)
    {
        // Use the existing native visuals. Do not invoke Markdown parsing,
        // virtualized previews, nested documents or file/link resolution.
        foreach (var row in owner.Body.GetVisualDescendants().OfType<FindTextBlock>())
        {
            if (!OwnsMarkdownHeadingRow(owner, row)) continue;
            var title = (row.Text ?? row.Inlines?.Text)?.Trim();
            if (string.IsNullOrEmpty(title)) continue;
            if (title.Length > MaximumMarkdownHeadingLabel)
            {
                var end = char.IsHighSurrogate(title[MaximumMarkdownHeadingLabel - 1])
                    ? MaximumMarkdownHeadingLabel - 1 : MaximumMarkdownHeadingLabel;
                title = title[..end] + "…";
            }
            yield return new(row, title);
        }
    }

    private void RefreshMarkdownHeadingNavigation()
    {
        RetireMarkdownHeadingNavigation();
        if (InspectorMarkdownHost.Child is not MarkdownBody body || InspectorMarkdownPreviewToggle.IsChecked != true)
            return;
        var revision = _markdownHeadingRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision == _markdownHeadingRevision && CurrentMarkdownHeadingOwner() is { } owner &&
                ReferenceEquals(owner.Body, body))
                InspectorMarkdownHeadingNavigation.IsVisible = MarkdownHeadingTargets(owner).Take(2).Count() == 2;
        }, DispatcherPriority.Loaded);
    }

    private void RetireMarkdownHeadingNavigation()
    {
        ++_markdownHeadingRevision;
        InspectorMarkdownHeadingNavigation.IsVisible = false;
        var flyout = _markdownHeadingFlyout;
        _markdownHeadingFlyout = null;
        if (flyout is { IsOpen: true }) flyout.Hide();
    }

    private void OpenMarkdownHeadingNavigation(object? sender, EventArgs args)
    {
        if (sender is not Flyout flyout || !ReferenceEquals(flyout, InspectorMarkdownHeadingNavigation.Flyout))
            return;
        flyout.Content = null;
        if (!InspectorMarkdownHeadingNavigation.IsEffectivelyVisible ||
            CurrentMarkdownHeadingOwner() is not { } owner) return;

        var targets = MarkdownHeadingTargets(owner).Take(MaximumMarkdownHeadingTargets).ToArray();
        if (targets.Length < 2) return;
        var choices = new StackPanel { MinWidth = 190, MaxWidth = 330, Spacing = 2 };
        flyout.Content = new ScrollViewer { MaxHeight = 300, Content = choices };
        var revision = ++_markdownHeadingRevision;
        _markdownHeadingFlyout = flyout;
        foreach (var target in targets)
        {
            var choice = new Button
            {
                Name = "InspectorMarkdownHeadingTarget", Classes = { "ghost", "row" },
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Content = new TextBlock { Text = target.Label, TextTrimming = TextTrimming.CharacterEllipsis },
                Padding = new Thickness(6 + (target.Row.SelectionHeadingLevel - 1) * 8, 4, 6, 4)
            };
            AutomationProperties.SetName(choice, target.Label);
            choice.Click += (_, _) =>
            {
                if (revision != _markdownHeadingRevision || !ReferenceEquals(_markdownHeadingFlyout, flyout) ||
                    !flyout.IsOpen || !choices.IsVisualAncestorOf(choice) || !choice.IsEffectivelyVisible ||
                    !OwnsMarkdownHeadingOwner(owner) || !OwnsMarkdownHeadingRow(owner, target.Row)) return;
                flyout.Hide();
                Dispatcher.UIThread.Post(() =>
                {
                    if (revision != _markdownHeadingRevision || !OwnsMarkdownHeadingOwner(owner) ||
                        !OwnsMarkdownHeadingRow(owner, target.Row)) return;
                    if (target.Row.Focus(NavigationMethod.Directional)) target.Row.BringIntoView();
                }, DispatcherPriority.Input);
            };
            choices.Children.Add(choice);
        }
    }

    private void CloseMarkdownHeadingNavigation(object? sender, EventArgs args)
    {
        if (sender is not Flyout flyout) return;
        if (ReferenceEquals(_markdownHeadingFlyout, flyout)) _markdownHeadingFlyout = null;
        flyout.Content = null;
    }
}
