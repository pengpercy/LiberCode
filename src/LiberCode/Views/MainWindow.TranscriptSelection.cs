using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.Views;

public partial class MainWindow
{
    private sealed record TranscriptSelectionClaim(MarkdownBody Body, FindTextBlock Text, Control Pane,
        bool Side, string ThreadId, string Source, long Visit, int Start, int End, Point Anchor);

    private TranscriptSelectionClaim? _transcriptSelection;

    private void WireTranscriptSelectionAction()
    {
        AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (args.Source is Visual source &&
                (ReferenceEquals(source, TranscriptSelectionCopy) || TranscriptSelectionCopy.IsVisualAncestorOf(source))) return;
            ClearTranscriptSelectionAction();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        LayoutUpdated += (_, _) => UpdateTranscriptSelectionAction();
        Deactivated += (_, _) => ClearTranscriptSelectionAction();
    }

    internal void ShowTranscriptSelectionAction(FindTextBlock text, Point anchor)
    {
        ClearTranscriptSelectionAction();
        if (_workspace is not { } workspace || !CanShowTranscriptSelection() ||
            text.SelectionOwner is not { } body || body.IsStreamingReply ||
            !text.IsEffectivelyVisible || text.FindAncestorOfType<ScrollViewer>() is not { } pane) return;
        var side = body.Classes.Contains("sideTranscriptSelection");
        if (!side && !body.Classes.Contains("mainTranscriptSelection")) return;
        var id = side ? workspace.SideThread?.ThreadId : workspace.ActiveThread?.ThreadId;
        if (id is null) return;
        _transcriptSelection = new(body, text, pane, side, id, body.SourceText, workspace.ComposerDraftVisit,
            text.SelectionStart, text.SelectionEnd, anchor);
        UpdateTranscriptSelectionAction();
    }

    private bool CanShowTranscriptSelection() =>
        IsActive && _workspace is { IsImportedPreview: false, IsOverlayOpen: false, IsSettingsOpen: false,
            IsAddProjectOpen: false, IsModelPickerOpen: false } && !DeleteConversationOverlay.IsVisible &&
        !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } &&
        !OpenedPopups.Any(popup => popup.IsLightDismissEnabled);

    private bool IsCurrentTranscriptSelection(TranscriptSelectionClaim claim)
    {
        if (_workspace is not { } workspace || !CanShowTranscriptSelection() ||
            workspace.ComposerDraftVisit != claim.Visit || !claim.Text.IsEffectivelyVisible ||
            !claim.Body.IsEffectivelyVisible || !claim.Pane.IsEffectivelyVisible || claim.Text.IsSelectingText ||
            !ReferenceEquals(claim.Text.SelectionOwner, claim.Body) ||
            !ReferenceEquals(TopLevel.GetTopLevel(claim.Text), this) || !claim.Body.IsVisualAncestorOf(claim.Text) ||
            claim.Start == claim.End || !claim.Text.CanCopy || claim.Body.HasBlockSelection ||
            claim.Text.SelectionStart != claim.Start || claim.Text.SelectionEnd != claim.End ||
            claim.Body.SourceText != claim.Source) return false;
        if (claim.Side)
            return workspace.IsRightPanelOpen && workspace.IsSideThreadTab && !workspace.IsViewingNativeAgent &&
                workspace.SideThread?.ThreadId == claim.ThreadId && workspace.SideThreadPreview == claim.Source &&
                Inspector.FindControl<Grid>("SideChat") is { IsEffectivelyVisible: true } side &&
                side.IsVisualAncestorOf(claim.Body);
        return workspace.ActiveThread?.ThreadId == claim.ThreadId &&
            claim.Body.Turn is { IsLive: false } turn && Timeline.IsVisualAncestorOf(claim.Body) &&
            workspace.ActiveTurns.Any(row => ReferenceEquals(row, turn));
    }

    private void UpdateTranscriptSelectionAction()
    {
        if (_transcriptSelection is not { } claim) return;
        if (!IsCurrentTranscriptSelection(claim) ||
            claim.Text.TranslatePoint(claim.Anchor, TranscriptSelectionOverlay) is not { } at ||
            claim.Pane.TranslatePoint(default, TranscriptSelectionOverlay) is not { } origin ||
            !double.IsFinite(at.X) || !double.IsFinite(at.Y))
        {
            ClearTranscriptSelectionAction();
            return;
        }

        var viewport = new Rect(origin, claim.Pane.Bounds.Size);
        var w = TranscriptSelectionCopy.Width;
        var h = TranscriptSelectionCopy.Height;
        if (!viewport.Contains(at) || viewport.Width < w || viewport.Height < h + 8)
        {
            ClearTranscriptSelectionAction();
            return;
        }
        var x = Math.Clamp(at.X - w / 2, viewport.X, viewport.Right - w);
        var y = at.Y - h - 8 >= viewport.Y ? at.Y - h - 8 : Math.Min(at.Y + 8, viewport.Bottom - h);
        Canvas.SetLeft(TranscriptSelectionCopy, x);
        Canvas.SetTop(TranscriptSelectionCopy, y);
        TranscriptSelectionCopy.IsVisible = true;
    }

    private bool TryDismissTranscriptSelectionOnEscape(KeyEventArgs args)
    {
        if (args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None ||
            _transcriptSelection is not { } claim) return false;
        UpdateTranscriptSelectionAction();
        if (!ReferenceEquals(_transcriptSelection, claim) || !TranscriptSelectionCopy.IsEffectivelyVisible) return false;
        if (args.Source is not Visual source || IsSidebarShortcutOwnedByTerminal(source)) return false;
        if (claim.Side && (Inspector.FindControl<Grid>("SideChat") is not { } side ||
            !(ReferenceEquals(side, source) || side.IsVisualAncestorOf(source)))) return false;
        ClearTranscriptSelectionAction();
        args.Handled = true;
        return true;
    }

    private void CopyTranscriptSelection(object? sender, RoutedEventArgs args)
    {
        if (_transcriptSelection is not { } claim || !TranscriptSelectionCopy.IsEffectivelyVisible) return;
        UpdateTranscriptSelectionAction();
        if (!ReferenceEquals(_transcriptSelection, claim)) return;
        ClearTranscriptSelectionAction();
        claim.Text.CopySelection();
    }

    private void ClearTranscriptSelectionAction()
    {
        if (_transcriptSelection is null) return;
        _transcriptSelection = null;
        TranscriptSelectionCopy.IsVisible = false;
    }
}
