using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ThreadDetails
{
    private MainWindowViewModel? _sectionWorkspace;
    private SectionOrderVisit? _sectionOrderVisit;
    private const double SectionGripThreshold = 4;
    private sealed record SectionGrip(string Id, StackPanel Section, Border Control);
    private sealed record SectionGripPress(SectionOrderVisit Visit, SectionGrip Source, IPointer Pointer, Point Origin)
    {
        internal bool Dragging { get; set; }
    }
    private SectionGrip[] _sectionGrips = [];
    private SectionGripPress? _sectionGripPress;
    private sealed record SectionOrderVisit(MainWindowViewModel Owner, TopLevel Host, long DraftVisit, string? ThreadId,
        MainWindowViewModel.DetailsSectionOrderReceipt Receipt);

    private void InitializeSectionOrdering()
    {
        if (ThreadDetailsReorder.Flyout is not Flyout menu) return;
        InitializeSectionGrips();
        AttachedToVisualTree += (_, _) => BindSectionOrder(DataContext as MainWindowViewModel);
        DetachedFromVisualTree += (_, _) => BindSectionOrder(null);
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) BindSectionOrder(DataContext as MainWindowViewModel);
        };
        menu.Opened += (_, _) =>
        {
            CancelSectionGrip();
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
        CancelSectionGrip();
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
        if (_sectionWorkspace is not { } workspace || !ReferenceEquals(sender, workspace)) return;
        if (args.PropertyName is nameof(MainWindowViewModel.DetailsSectionOrder) or nameof(MainWindowViewModel.CanConfigureRecordedThreadDetails)
            or nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.ComposerDraftVisit)
            or nameof(MainWindowViewModel.ShowInlineThreadDetails))
            CancelSectionGrip();
        if (args.PropertyName is nameof(MainWindowViewModel.DetailsSectionOrder) or nameof(MainWindowViewModel.CanConfigureRecordedThreadDetails))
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

    private void InitializeSectionGrips()
    {
        _sectionGrips =
        [
            new("workspace", ThreadDetailsWorkspaceSection, ThreadDetailsWorkspaceGrip),
            new("diagnostics", ThreadDetailsDiagnosticsSection, ThreadDetailsDiagnosticsGrip),
            new("git", ThreadDetailsGitSection, ThreadDetailsGitGrip),
            new("relationships", ThreadDetailsRelationshipsSection, ThreadDetailsRelationshipsGrip)
        ];
        foreach (var grip in _sectionGrips)
        {
            grip.Control.PointerPressed += BeginSectionGrip;
            grip.Control.PointerMoved += MoveSectionGrip;
            grip.Control.PointerReleased += ReleaseSectionGrip;
            grip.Control.PointerCaptureLost += (_, args) =>
            {
                if (_sectionGripPress is { } press && ReferenceEquals(press.Source.Control, grip.Control) &&
                    ReferenceEquals(press.Pointer, args.Pointer))
                    CancelSectionGrip();
            };
        }
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (_sectionGripPress is null || args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None) return;
            CancelSectionGrip();
            args.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty && !IsVisible) CancelSectionGrip();
        };
    }

    private bool MountedSectionOrderMatches(IReadOnlyList<string> order) =>
        order.Count == _sectionGrips.Length && ThreadDetailsBlockHost.Children.Count == _sectionGrips.Length &&
        order.Select(id => _sectionGrips.SingleOrDefault(grip => grip.Id == id)?.Section)
            .SequenceEqual(ThreadDetailsBlockHost.Children);

    private bool IsMountedSectionGrip(SectionGrip grip, TopLevel host) =>
        grip.Control.IsEffectivelyVisible && grip.Control.IsEffectivelyEnabled && grip.Section.IsEffectivelyVisible &&
        ReferenceEquals(grip.Section.Parent, ThreadDetailsBlockHost) && grip.Section.IsVisualAncestorOf(grip.Control) &&
        ReferenceEquals(TopLevel.GetTopLevel(grip.Control), host);

    private bool OwnsSectionGrip(SectionGripPress press) =>
        IsEffectivelyVisible && ReferenceEquals(_sectionWorkspace, press.Visit.Owner) &&
        ReferenceEquals(DataContext, press.Visit.Owner) && ReferenceEquals(TopLevel.GetTopLevel(this), press.Visit.Host) &&
        press.Visit.Owner.CanConfigureRecordedThreadDetails && !press.Visit.Owner.IsOverlayOpen &&
        !press.Visit.Owner.IsSettingsOpen && press.Visit.DraftVisit == press.Visit.Owner.ComposerDraftVisit &&
        press.Visit.ThreadId == press.Visit.Owner.ActiveThread?.ThreadId &&
        ThreadDetailsReorder.Flyout is not Flyout { IsOpen: true } &&
        MountedSectionOrderMatches(press.Visit.Receipt.Order) && IsMountedSectionGrip(press.Source, press.Visit.Host);

    private SectionGrip? HitSectionGrip(TopLevel host, Point point)
    {
        // InputHitTest is the actual mounted visual, not the captured event source.
        // Do not infer a target from an invisible section or a point outside this card.
        if (host.InputHitTest(point) is not Visual hit || !this.IsVisualAncestorOf(hit)) return null;
        return _sectionGrips.FirstOrDefault(grip => IsMountedSectionGrip(grip, host) &&
            (ReferenceEquals(hit, grip.Section) || grip.Section.IsVisualAncestorOf(hit)));
    }

    private void BeginSectionGrip(object? sender, PointerPressedEventArgs args)
    {
        if (args.Handled || args.Pointer.Type != PointerType.Mouse || args.KeyModifiers != KeyModifiers.None ||
            sender is not Border control || _sectionGrips.FirstOrDefault(grip => ReferenceEquals(grip.Control, control)) is not { } source ||
            args.GetCurrentPoint(control).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        CancelSectionGrip();
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } host ||
            _sectionWorkspace is not { CanConfigureRecordedThreadDetails: true } owner || !ReferenceEquals(DataContext, owner) ||
            owner.IsOverlayOpen || owner.IsSettingsOpen || ThreadDetailsReorder.Flyout is Flyout { IsOpen: true } ||
            !IsMountedSectionGrip(source, host) ||
            host.InputHitTest(args.GetPosition(host)) is not Visual hit ||
            !(ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit))) return;
        // Reading a newer peer setting can reorder the card. A press on the
        // old geometry must not become a gesture on a newly moved section.
        var prior = owner.DetailsSectionOrder.ToArray();
        if (owner.ReadDetailsSectionOrder() is not { } receipt || !prior.SequenceEqual(receipt.Order) ||
            !MountedSectionOrderMatches(receipt.Order)) return;
        var press = new SectionGripPress(new(owner, host, owner.ComposerDraftVisit, owner.ActiveThread?.ThreadId, receipt),
            source, args.Pointer, args.GetPosition(host));
        if (!OwnsSectionGrip(press)) return;
        _sectionGripPress = press;
        args.Pointer.Capture(control);
        if (!ReferenceEquals(args.Pointer.Captured, control)) { CancelSectionGrip(); return; }
        control.Focus();
        args.Handled = true;
    }

    private void MoveSectionGrip(object? sender, PointerEventArgs args)
    {
        if (_sectionGripPress is not { } press || !ReferenceEquals(args.Pointer, press.Pointer)) return;
        if (!OwnsSectionGrip(press) || !ReferenceEquals(args.Pointer.Captured, press.Source.Control) ||
            !args.GetCurrentPoint(press.Source.Control).Properties.IsLeftButtonPressed || args.KeyModifiers != KeyModifiers.None)
        {
            CancelSectionGrip();
            return;
        }
        var movement = args.GetPosition(press.Visit.Host) - press.Origin;
        if (!press.Dragging && Math.Abs(movement.Y) >= SectionGripThreshold &&
            Math.Abs(movement.Y) >= Math.Abs(movement.X))
            press.Dragging = true;
        if (press.Dragging)
        {
            var target = HitSectionGrip(press.Visit.Host, args.GetPosition(press.Visit.Host));
            foreach (var grip in _sectionGrips)
            {
                grip.Control.Classes.Set("dragSource", ReferenceEquals(grip, press.Source));
                grip.Control.Classes.Set("dragTarget", ReferenceEquals(grip, target) && !ReferenceEquals(grip, press.Source));
            }
        }
        args.Handled = true;
    }

    private void ReleaseSectionGrip(object? sender, PointerReleasedEventArgs args)
    {
        if (_sectionGripPress is not { } press || !ReferenceEquals(args.Pointer, press.Pointer)) return;
        if (args.GetCurrentPoint(press.Source.Control).Properties.IsLeftButtonPressed) return;
        var target = press.Dragging && args.KeyModifiers == KeyModifiers.None &&
            ReferenceEquals(args.Pointer.Captured, press.Source.Control) && OwnsSectionGrip(press)
            ? HitSectionGrip(press.Visit.Host, args.GetPosition(press.Visit.Host)) : null;
        CancelSectionGrip();
        args.Handled = true;
        if (target is null || ReferenceEquals(target, press.Source) || !OwnsSectionGrip(press) ||
            !IsMountedSectionGrip(target, press.Visit.Host)) return;
        var saved = press.Visit.Owner.TryMoveDetailsSectionOrder(press.Visit.Receipt, press.Source.Id, target.Id);
        ToolTip.SetTip(ThreadDetailsReorder, saved ? null : UiText.T("未能保存详情区块顺序。"));
    }

    internal void CancelSectionGrip()
    {
        var press = _sectionGripPress;
        _sectionGripPress = null;
        foreach (var grip in _sectionGrips)
        {
            grip.Control.Classes.Set("dragSource", false);
            grip.Control.Classes.Set("dragTarget", false);
        }
        if (press is not null && ReferenceEquals(press.Pointer.Captured, press.Source.Control))
            press.Pointer.Capture(null);
    }
}
