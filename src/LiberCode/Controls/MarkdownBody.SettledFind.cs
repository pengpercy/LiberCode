using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<SettledAssistantFindMark?> SettledFindMarkProperty =
        AvaloniaProperty.Register<MarkdownBody, SettledAssistantFindMark?>(nameof(SettledFindMark));

    public SettledAssistantFindMark? SettledFindMark
    {
        get => GetValue(SettledFindMarkProperty);
        set => SetValue(SettledFindMarkProperty, value);
    }

    private FindTextBlock? _settledFindBlock;
    private MainWindowViewModel? _settledFindWorkspace;
    private ChatTurnViewModel? _settledFindOwner;
    private bool _settledFindRefreshPending;

    // Attachment precedes some ContentPresenter layout work. The coalesced
    // presentation callback always resolves the latest exact owner/receipt;
    // it never captures a recycled block or navigation target.
    private void QueueSettledFindMarkRefresh()
    {
        if (_settledFindRefreshPending || SettledFindMark is null || !this.IsAttachedToVisualTree()) return;
        _settledFindRefreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _settledFindRefreshPending = false;
            RefreshSettledFindMark();
        }, DispatcherPriority.Loaded);
    }

    private void ClearSettledFindMark()
    {
        _settledFindBlock?.MarkActiveFindOffset(null);
        _settledFindBlock = null;
        if (_settledFindWorkspace is { } workspace)
            workspace.PropertyChanged -= SettledFindWorkspaceChanged;
        _settledFindWorkspace = null;
        if (_settledFindOwner is { } owner)
            owner.PropertyChanged -= SettledFindOwnerChanged;
        _settledFindOwner = null;
    }

    private void SettledFindOwnerChanged(object? sender, PropertyChangedEventArgs args)
    {
        // A same-text Record replacement can become inherited/interrupted
        // before the enclosing timeline revision queues its next Find read.
        if (ReferenceEquals(sender, _settledFindOwner) &&
            args.PropertyName is nameof(ChatTurnViewModel.Record) or nameof(ChatTurnViewModel.IsLive) or
                nameof(ChatTurnViewModel.HasFinalReply) or nameof(ChatTurnViewModel.AssistantDisplayMarkdown))
            RefreshSettledFindMark();
    }

    private void SettledFindWorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _settledFindWorkspace) &&
            args.PropertyName is nameof(MainWindowViewModel.IsThreadFindOpen) or
                nameof(MainWindowViewModel.ActiveThreadFindHit) or nameof(MainWindowViewModel.ThreadFindQuery) or
                nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.ComposerDraftVisit) or
                MainWindowViewModel.SettledFindProjectPropertyName or nameof(MainWindowViewModel.SupportsLiteralPreTranscript))
            RefreshSettledFindMark();
    }

    private void RefreshSettledFindMark()
    {
        ClearSettledFindMark();
        if (_renderDirty || Name != "SettledAssistantMessage" || !IsVisible || !this.IsAttachedToVisualTree() ||
            IsStreamingReply || InertAttachment || InsideMarkdownDisclosure || _findBlocks.Count != 1 ||
            SettledFindMark is not { } mark || Turn is not { IsLive: false, IsReadOnlyConversation: false } owner ||
            !owner.HasFinalReply || owner.Record.IsInherited || owner.Record.Execution is { Status: not ThreadStatus.Completed } ||
            !ReferenceEquals(mark.Owner, owner) || !ReferenceEquals(owner.SettledAssistantFindMark, mark) ||
            !ReferenceEquals(DataContext, owner) || !ReferenceEquals(_renderedTurn, owner) ||
            mark.Hit.TurnId != owner.Record.TurnId || mark.Source != SourceText || mark.Source != _renderedSource ||
            mark.Source != owner.AssistantDisplayMarkdown || mark.Query.Length == 0 ||
            mark.Query != FindQuery?.Trim() ||
            TopLevel.GetTopLevel(this) is not MainWindow window ||
            this.FindAncestorOfType<MessagesTimeline>() is not { } timeline ||
            !ReferenceEquals(window.FindControl<MessagesTimeline>("Timeline"), timeline) ||
            window.DataContext is not MainWindowViewModel workspace || !ReferenceEquals(timeline.DataContext, workspace) ||
            !workspace.IsThreadFindOpen || workspace.ActiveThreadFindHit != mark.Hit ||
            workspace.ThreadFindQuery.Trim() != mark.Query || workspace.ActiveThread?.ThreadId != mark.ThreadId ||
            workspace.ComposerDraftVisit != mark.Visit || !workspace.SupportsLiteralPreTranscript ||
            !workspace.HasLocalSettledFindProject ||
            !workspace.ActiveTurns.Any(turn => ReferenceEquals(turn, owner))) return;

        var block = _findBlocks[0];
        // Identity proof for this single ordinary paragraph: the literal
        // layout, source, query, ordinal and canonical hit offset all agree.
        // Do not project a raw offset through rich spans or generated content.
        if (!ReferenceEquals(block.SelectionOwner, this) || !this.IsVisualAncestorOf(block) ||
            (block.Text ?? block.Inlines?.Text) != mark.Source || block.FindQuery?.Trim() != mark.Query)
            return;
        var spans = block.FindSpans();
        if (mark.Hit.Occurrence < 0 || mark.Hit.Occurrence >= spans.Length ||
            spans[mark.Hit.Occurrence].Offset != mark.Hit.Offset) return;
        _settledFindBlock = block;
        _settledFindWorkspace = workspace;
        workspace.PropertyChanged += SettledFindWorkspaceChanged;
        _settledFindOwner = owner;
        owner.PropertyChanged += SettledFindOwnerChanged;
        block.MarkActiveFindOffset(mark.Hit.Offset);
    }
}
