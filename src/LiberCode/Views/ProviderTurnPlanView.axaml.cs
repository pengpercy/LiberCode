using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ProviderTurnPlanView : UserControl
{
    private ProviderTurnPlan? _plan;
    private string _body = "";
    private PlanProposalDisclosure _disclosure;
    private bool _manuallyExpanded;
    private bool _findRevealed;

    public ProviderTurnPlanView()
    {
        InitializeComponent();
        RefreshPlan();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        RefreshPlan();
    }

    private void RefreshPlan()
    {
        if (SearchPlanProposal is null || ReferenceEquals(_plan, DataContext)) return;
        _plan = DataContext as ProviderTurnPlan;
        _body = _plan?.ProposedMarkdown ?? "";
        _disclosure = PlanProposalDisclosure.Analyze(_body);
        _manuallyExpanded = _findRevealed = false;
        RefreshDisclosure();
    }

    private bool IsCollapsed => _disclosure.CanCollapse && !_manuallyExpanded && !_findRevealed;

    private void RefreshDisclosure()
    {
        var folded = IsCollapsed;
        SearchPlanProposal.Text = folded ? _body[.._disclosure.PreviewLength] : _body;
        PlanPreviewOmission.IsVisible = folded && _disclosure.PreviewLength < _body.Length;
        PlanDisclosureButton.IsVisible = _disclosure.CanCollapse;
        PlanDisclosureButton.Content = UiText.T(folded ? "展开计划" : "收起计划");
    }

    private void ToggleProposalDisclosure(object? sender, RoutedEventArgs e)
    {
        if (!_disclosure.CanCollapse || sender is not Button header) return;
        this.FindAncestorOfType<MessagesTimeline>()?.OnUserPlanDisclosureToggle(this, header);
        _manuallyExpanded = IsCollapsed;
        _findRevealed = false;
        RefreshDisclosure();
    }

    // Called only on the exact selected plan row by the timeline Find handler.
    internal bool RevealFindOccurrence(int indexInMessage)
    {
        if (!IsCollapsed || indexInMessage < 0 || SearchPlanProposal.FindQuery?.Trim() is not { Length: > 0 } query)
            return false;
        var span = ThreadFind.LayoutOccurrences(_body, query, null).Skip(indexInMessage).FirstOrDefault();
        if (!_disclosure.HidesOccurrence(span.Offset, span.Length)) return false;
        _findRevealed = true;
        RefreshDisclosure();
        return true;
    }

    internal void ClearFindReveal()
    {
        if (!_findRevealed) return;
        _findRevealed = false;
        RefreshDisclosure();
    }
}
