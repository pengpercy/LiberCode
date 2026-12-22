using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ThreadDetails
{
    private MainWindowViewModel? _sectionWorkspace;
    private SectionOrderVisit? _sectionOrderVisit;
    private sealed record SectionOrderVisit(MainWindowViewModel Owner, TopLevel Host, long DraftVisit, string? ThreadId,
        MainWindowViewModel.DetailsSectionOrderReceipt Receipt);

    private void InitializeSectionOrdering()
    {
        if (ThreadDetailsReorder.Flyout is not Flyout menu) return;
        AttachedToVisualTree += (_, _) => BindSectionOrder(DataContext as MainWindowViewModel);
        DetachedFromVisualTree += (_, _) => BindSectionOrder(null);
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) BindSectionOrder(DataContext as MainWindowViewModel);
        };
        menu.Opened += (_, _) =>
        {
            _sectionOrderVisit = null;
            if (IsEffectivelyVisible && TopLevel.GetTopLevel(this) is { } host && ReferenceEquals(DataContext, _sectionWorkspace) &&
                _sectionWorkspace is { CanConfigureRecordedThreadDetails: true } workspace &&
                workspace.ReadDetailsSectionOrder() is { } receipt)
                _sectionOrderVisit = new(workspace, host, workspace.ComposerDraftVisit, workspace.ActiveThread?.ThreadId, receipt);
            if (menu.Content is not Panel panel) return;
            foreach (var button in panel.GetVisualDescendants().OfType<Button>())
                if (button.Tag is string action)
                    button.IsEnabled = _sectionOrderVisit is { } visit &&
                        MainWindowViewModel.DetailsSectionOrderAfter(visit.Receipt, action) is not null;
        };
        menu.Closed += (_, _) => _sectionOrderVisit = null;
    }

    private void BindSectionOrder(MainWindowViewModel? workspace)
    {
        _sectionOrderVisit = null;
        if (_sectionWorkspace is { } prior) prior.PropertyChanged -= OnSectionOrderChanged;
        _sectionWorkspace = workspace;
        if (workspace is not null)
        {
            workspace.PropertyChanged += OnSectionOrderChanged;
            workspace.ReadDetailsSectionOrder();
            ApplySectionOrder(workspace);
        }
    }

    private void OnSectionOrderChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_sectionWorkspace is { } workspace && ReferenceEquals(sender, workspace) &&
            args.PropertyName is nameof(MainWindowViewModel.DetailsSectionOrder) or nameof(MainWindowViewModel.CanConfigureRecordedThreadDetails))
            ApplySectionOrder(workspace);
    }

    private void ApplySectionOrder(MainWindowViewModel workspace)
    {
        var sections = ThreadDetailsBlockHost.Children;
        if (sections.Count != 4) return;
        IReadOnlyList<string> order = workspace.CanConfigureRecordedThreadDetails ? workspace.DetailsSectionOrder :
            ["workspace", "diagnostics", "git", "relationships"];
        for (var i = 0; i < order.Count; i++)
        {
            var section = order[i] switch
            {
                "workspace" => ThreadDetailsWorkspaceSection,
                "diagnostics" => ThreadDetailsDiagnosticsSection,
                "git" => ThreadDetailsGitSection,
                "relationships" => ThreadDetailsRelationshipsSection,
                _ => null
            };
            if (section is not null && sections.IndexOf(section) is var current && current >= 0 && current != i)
                sections.Move(current, i);
        }
    }

    private void ChangeSectionOrder(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string action, IsEffectivelyEnabled: true } button ||
            ThreadDetailsReorder.Flyout is not Flyout { IsOpen: true, Content: Panel content } menu ||
            !content.IsVisualAncestorOf(button) || _sectionOrderVisit is not { } visit ||
            !ReferenceEquals(visit.Owner, _sectionWorkspace) || !ReferenceEquals(DataContext, visit.Owner) ||
            !IsEffectivelyVisible || !ReferenceEquals(TopLevel.GetTopLevel(this), visit.Host) ||
            visit.DraftVisit != visit.Owner.ComposerDraftVisit || visit.ThreadId != visit.Owner.ActiveThread?.ThreadId) return;
        _sectionOrderVisit = null;
        var saved = visit.Owner.TryChangeDetailsSectionOrder(visit.Receipt, action);
        menu.Hide();
        ToolTip.SetTip(ThreadDetailsReorder, saved ? null : UiText.T("未能保存详情区块顺序。"));
    }
}
