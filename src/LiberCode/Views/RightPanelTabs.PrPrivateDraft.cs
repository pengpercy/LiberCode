using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record PrivatePrEditor(MainWindowViewModel Workspace,
        MainWindowViewModel.PrPrivateDraftOwner Owner, PrPrivateDraftReceipt Receipt);
    private PrivatePrEditor? _privatePrEditor;
    private bool _privatePrSaving;
    private bool _privatePrConflict;
    private MainWindowViewModel.PrPrivateDraftOwner? _privatePrNoticeOwner;

    private void WirePrivatePrDraft()
    {
        PrPrivateReviewSummary.TextChanged += (_, _) => UpdatePrivatePrDraftSave();
        PrPrivateCommentBody.TextChanged += (_, _) => UpdatePrivatePrDraftSave();
    }

    private void RefreshPrivatePrDraftSurface()
    {
        var workspace = _workspace;
        if (_privatePrNoticeOwner is { } notice && (workspace is null ||
            !workspace.OwnsPrPrivateDraft(notice, requireForeground: false)))
        {
            _privatePrNoticeOwner = null;
            PrPrivateReviewDraftNotice.Text = "";
            PrPrivateReviewDraftNotice.IsVisible = false;
        }
        if (_privatePrEditor is { } editor && (!ReferenceEquals(workspace, editor.Workspace) ||
            !ReferenceEquals(DataContext, workspace) || !this.IsAttachedToVisualTree() ||
            !editor.Workspace.OwnsPrPrivateDraft(editor.Owner, requireForeground: false)))
            RetirePrivatePrDraft();
        var canOpen = _privatePrEditor is null && this.IsAttachedToVisualTree() &&
            workspace?.CapturePrPrivateDraftOwner() is not null;
        PrPrivateReviewDraftButton.IsVisible = canOpen;
        PrPrivateReviewDraftHost.IsVisible = canOpen || _privatePrEditor is not null || _privatePrNoticeOwner is not null;
        UpdatePrivatePrDraftSave();
    }

    private void RetirePrivatePrDraft()
    {
        // No automatic write, including on detach, view changes or failure.
        _privatePrEditor = null;
        _privatePrConflict = false;
        _privatePrNoticeOwner = null;
        PrPrivateReviewDraftNotice.Text = "";
        PrPrivateReviewDraftNotice.IsVisible = false;
        PrPrivateReviewDraftPanel.IsVisible = false;
        PrPrivateReviewDraftButton.IsVisible = false;
        PrPrivateReviewDraftHost.IsVisible = false;
        PrPrivateReviewSummary.Text = "";
        PrPrivateCommentBody.Text = "";
        PrPrivateReviewDraftStatus.Text = "";
    }

    private bool OwnsPrivatePrEditor(PrivatePrEditor editor) =>
        ReferenceEquals(_privatePrEditor, editor) && ReferenceEquals(_workspace, editor.Workspace) &&
        ReferenceEquals(DataContext, editor.Workspace) && this.IsAttachedToVisualTree() &&
        PrPrivateReviewDraftPanel.IsEffectivelyVisible && PrPrivateReviewSummary.IsEffectivelyVisible &&
        PrPrivateCommentBody.IsEffectivelyVisible && this.IsVisualAncestorOf(PrPrivateReviewDraftPanel) &&
        TopLevel.GetTopLevel(PrPrivateReviewDraftPanel) is Window { IsActive: true } &&
        editor.Workspace.OwnsPrPrivateDraft(editor.Owner);

    private void OpenPrivatePrDraftClick(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, PrPrivateReviewDraftButton) ||
            !MountedPrivatePrControl(PrPrivateReviewDraftButton) ||
            _privatePrEditor is not null || _workspace is not { } workspace ||
            workspace.CapturePrPrivateDraftOwner() is not { } owner) return;
        args.Handled = true;
        var receipt = workspace.ReadOwnedPrivatePrDraft(owner);
        if (receipt is null || !ReferenceEquals(_workspace, workspace) || !workspace.OwnsPrPrivateDraft(owner))
        {
            _privatePrNoticeOwner = owner;
            PrPrivateReviewDraftNotice.Text = UiText.T("无法读取本机私人 PR 草稿。");
            PrPrivateReviewDraftNotice.IsVisible = true;
            return;
        }
        var editor = new PrivatePrEditor(workspace, owner, receipt);
        _privatePrEditor = editor;
        _privatePrConflict = false;
        _privatePrNoticeOwner = null;
        PrPrivateReviewDraftNotice.Text = "";
        PrPrivateReviewDraftNotice.IsVisible = false;
        PrPrivateReviewSummary.Text = receipt.Summary;
        PrPrivateCommentBody.Text = receipt.CommentBody;
        PrPrivateReviewDraftPanel.IsVisible = true;
        PrPrivateReviewDraftButton.IsVisible = false;
        PrPrivateReviewDraftStatus.Text = UiText.T("仅保存在本机，不会提交。");
        UpdatePrivatePrDraftSave();
    }

    private void SavePrivatePrDraftClick(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, PrPrivateReviewDraftSave) ||
            !MountedPrivatePrControl(PrPrivateReviewDraftSave) ||
            _privatePrSaving || _privatePrConflict || _privatePrEditor is not { } editor || !OwnsPrivatePrEditor(editor)) return;
        args.Handled = true;
        var summary = PrPrivateReviewSummary.Text ?? "";
        var comment = PrPrivateCommentBody.Text ?? "";
        if (summary == editor.Receipt.Summary && comment == editor.Receipt.CommentBody) return;
        bool Owns() => OwnsPrivatePrEditor(editor) && (PrPrivateReviewSummary.Text ?? "") == summary &&
            (PrPrivateCommentBody.Text ?? "") == comment && MountedPrivatePrControl(PrPrivateReviewDraftSave);
        _privatePrSaving = true;
        try
        {
            var saved = editor.Workspace.TrySaveOwnedPrivatePrDraft(editor.Owner, editor.Receipt, summary, comment, Owns);
            if (!Owns()) return;
            if (saved is null)
            {
                _privatePrConflict = true;
                PrPrivateReviewDraftStatus.Text = UiText.T("私人 PR 草稿已变更或不可用。关闭后重新打开，不会覆盖已保存草稿。");
                // Keep the original receipt and unsaved fields; a retry can
                // never overwrite a newer durable record.
                return;
            }
            _privatePrEditor = editor with { Receipt = saved };
            PrPrivateReviewDraftStatus.Text = UiText.T("已保存在本机，未提交。");
        }
        finally
        {
            _privatePrSaving = false;
            UpdatePrivatePrDraftSave();
        }
    }

    private void ClosePrivatePrDraftClick(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, PrPrivateReviewDraftClose) ||
            !MountedPrivatePrControl(PrPrivateReviewDraftClose)) return;
        args.Handled = true;
        RetirePrivatePrDraft();
        RefreshPrivatePrDraftSurface();
    }

    private bool MountedPrivatePrControl(Control control) =>
        ReferenceEquals(DataContext, _workspace) && this.IsAttachedToVisualTree() &&
        control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.IsAttachedToVisualTree() &&
        this.IsVisualAncestorOf(control) && TopLevel.GetTopLevel(control) is Window { IsActive: true };

    private void UpdatePrivatePrDraftSave()
    {
        if (_privatePrEditor is not { } editor || !OwnsPrivatePrEditor(editor))
        {
            PrPrivateReviewDraftSave.IsEnabled = false;
            return;
        }
        var summary = PrPrivateReviewSummary.Text ?? "";
        var comment = PrPrivateCommentBody.Text ?? "";
        PrPrivateReviewDraftSave.IsEnabled = !_privatePrSaving && !_privatePrConflict &&
            summary.Length <= SqliteOrchestrationEngine.PrPrivateDraftFieldLimit &&
            comment.Length <= SqliteOrchestrationEngine.PrPrivateDraftFieldLimit &&
            (summary != editor.Receipt.Summary || comment != editor.Receipt.CommentBody);
        if (PrPrivateReviewDraftSave.IsEnabled)
            PrPrivateReviewDraftStatus.Text = UiText.T("有未保存的私人草稿。");
    }

    // Structural focus isolation applies even if the editor owner went stale
    // between key routing and its retirement. It can never route to AI Send.
    internal bool OwnsPrivatePrDraftKeyFocus(object? source, object? focused, out bool preedit)
    {
        preedit = false;
        if (source is not Control origin || focused is not Control focus ||
            !this.IsAttachedToVisualTree() || !this.IsVisualAncestorOf(origin) ||
            !this.IsVisualAncestorOf(focus)) return false;
        foreach (var control in new Control[] { PrPrivateReviewDraftButton, PrPrivateReviewSummary,
            PrPrivateCommentBody, PrPrivateReviewDraftSave, PrPrivateReviewDraftClose })
        {
            if (!control.IsAttachedToVisualTree() ||
                TopLevel.GetTopLevel(control) != TopLevel.GetTopLevel(this) ||
                !(ReferenceEquals(origin, control) || control.IsVisualAncestorOf(origin)) ||
                !(ReferenceEquals(focus, control) || control.IsVisualAncestorOf(focus))) continue;
            preedit = control is TextBox && control.GetVisualDescendants().OfType<TextPresenter>()
                .Any(p => p.PreeditText is { Length: > 0 });
            return true;
        }
        return false;
    }
}
