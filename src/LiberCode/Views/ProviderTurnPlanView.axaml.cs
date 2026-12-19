using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ProviderTurnPlanView : UserControl
{
    public static readonly StyledProperty<bool> ChecklistSupersededProperty =
        AvaloniaProperty.Register<ProviderTurnPlanView, bool>(nameof(ChecklistSuperseded));

    public bool ChecklistSuperseded
    {
        get => GetValue(ChecklistSupersededProperty);
        set => SetValue(ChecklistSupersededProperty, value);
    }

    private ProviderTurnPlan? _plan;
    private string _body = "";
    private string _displayBody = "";
    private PlanProposalDisclosure _disclosure;
    private bool _manuallyExpanded;
    private bool _findRevealed;
    private bool _exporting;
    internal Func<TopLevel, byte[], Task<bool>> SavePlanBytesAsync { get; set; } = SavePlanWithPickerAsync;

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

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_plan is not null)
        {
            _manuallyExpanded = this.FindAncestorOfType<MessagesTimeline>()?.IsManualPlanDisclosureExpanded(this) == true;
            RefreshDisclosure();
        }
    }

    private void RefreshPlan()
    {
        if (SearchPlanProposal is null || ReferenceEquals(_plan, DataContext)) return;
        _plan = DataContext as ProviderTurnPlan;
        _body = _plan?.ProposedMarkdown ?? "";
        var display = ProviderPlanDisplay.Analyze(_body);
        ProposalTitle.Text = display.Title;
        ProposalTitle.IsVisible = display.Title is not null;
        DefaultProposalTitle.IsVisible = display.Title is null;
        _displayBody = display.Body;
        _disclosure = PlanProposalDisclosure.Analyze(_displayBody);
        PlanPreviewFenceCloser.Text = _disclosure.ClosingFenceForPrefix(_displayBody);
        _findRevealed = false;
        _manuallyExpanded = _plan is not null &&
            this.FindAncestorOfType<MessagesTimeline>()?.IsManualPlanDisclosureExpanded(this) == true;
        SetExportStatus(null);
        RefreshDisclosure();
    }

    private bool IsCollapsed => _disclosure.CanCollapse && !_manuallyExpanded && !_findRevealed;

    private void RefreshDisclosure()
    {
        var folded = IsCollapsed;
        SearchPlanProposal.Text = folded ? _displayBody[.._disclosure.PreviewLength] : _displayBody;
        PlanPreviewOmission.IsVisible = folded && _disclosure.PreviewLength < _displayBody.Length;
        PlanPreviewFenceCloser.IsVisible = PlanPreviewOmission.IsVisible && PlanPreviewFenceCloser.Text is { Length: > 0 };
        PlanDisclosureButton.IsVisible = _disclosure.CanCollapse;
        PlanDisclosureButton.Content = UiText.T(folded ? "展开计划" : "收起计划");
    }

    private void ToggleProposalDisclosure(object? sender, RoutedEventArgs e)
    {
        if (!_disclosure.CanCollapse || sender is not Button header) return;
        var timeline = this.FindAncestorOfType<MessagesTimeline>();
        timeline?.OnUserPlanDisclosureToggle(this, header);
        _manuallyExpanded = IsCollapsed;
        _findRevealed = false;
        timeline?.RememberManualPlanDisclosure(this, _manuallyExpanded);
        RefreshDisclosure();
    }

    private async void CopyPlan(object? sender, RoutedEventArgs args)
    {
        if (_exporting || _plan is not { HasProposal: true } plan || TopLevel.GetTopLevel(this) is not { } owner) return;
        args.Handled = true;
        var body = _body;
        _exporting = true;
        try
        {
            if (owner.Clipboard is not { } clipboard) throw new InvalidOperationException();
            await clipboard.SetTextAsync(body);
            if (ReferenceEquals(_plan, plan)) SetExportStatus("计划已复制");
        }
        catch (Exception)
        {
            if (ReferenceEquals(_plan, plan)) SetExportStatus("无法复制计划");
        }
        finally { _exporting = false; }
    }

    private async void SavePlan(object? sender, RoutedEventArgs args)
    {
        if (_exporting || _plan is not { HasProposal: true } plan || TopLevel.GetTopLevel(this) is not { } owner) return;
        args.Handled = true;
        var body = _body;
        _exporting = true;
        SetExportStatus(null);
        try
        {
            // Capture and encode before the picker opens. A provider update or
            // a recycled row cannot replace the proposal the user selected.
            var contents = ProviderPlanMarkdownExport.Encode(body);
            if (await SavePlanBytesAsync(owner, contents) && ReferenceEquals(_plan, plan))
                SetExportStatus("计划已保存");
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (ReferenceEquals(_plan, plan)) SetExportStatus("无法保存计划");
        }
        finally { _exporting = false; }
    }

    private static async Task<bool> SavePlanWithPickerAsync(TopLevel owner, byte[] contents)
    {
        var storage = owner.StorageProvider;
        if (!storage.CanSave) throw new InvalidOperationException();
        using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = UiText.T("另存计划为 Markdown…"),
            SuggestedFileName = ProviderPlanMarkdownExport.SuggestedFileName,
            DefaultExtension = "md",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("Markdown") { Patterns = ["*.md", "*.markdown"] }],
        });
        if (file is null) return false;
        if (!ProviderPlanMarkdownExport.IsLocalTarget(file.Path, file.TryGetLocalPath())) throw new IOException();
        await using var output = await file.OpenWriteAsync();
        await ProviderPlanMarkdownExport.WriteAsync(output, contents);
        return true;
    }

    private void SetExportStatus(string? message)
    {
        PlanExportStatus.Text = message is null ? "" : UiText.T(message);
        PlanExportStatus.IsVisible = message is not null;
    }

    // Called only on the exact selected plan row by the timeline Find handler.
    internal bool RevealFindOccurrence(int indexInMessage)
    {
        if (!IsCollapsed || indexInMessage < 0 || SearchPlanProposal.FindQuery?.Trim() is not { Length: > 0 } query)
            return false;
        var span = ThreadFind.LayoutOccurrences(_displayBody, query, null).Skip(indexInMessage).FirstOrDefault();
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
