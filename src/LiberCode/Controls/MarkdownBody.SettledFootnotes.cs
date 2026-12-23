using Avalonia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<bool> EnableSettledChatFootnotesProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(EnableSettledChatFootnotes));

    public bool EnableSettledChatFootnotes
    {
        get => GetValue(EnableSettledChatFootnotesProperty);
        set => SetValue(EnableSettledChatFootnotesProperty, value);
    }

    private sealed record SettledFootnoteOwner(MessagesTimeline Timeline, MainWindowViewModel Workspace,
        ChatTurnViewModel Turn, ChatTurnRecord Record, string ThreadId, long Visit, string Source);
    private SettledFootnoteOwner? _renderedChatFootnoteOwner;
    private long _chatFootnoteMount;
    private bool _chatFootnoteRefreshQueued;

    private bool WantsSettledFootnotes(string source) => EnableSettledChatFootnotes &&
        Name == "SettledAssistantMessage" && !IsStreamingReply && !InertAttachment &&
        !InsideMarkdownDisclosure && source.Contains("[^", StringComparison.Ordinal) &&
        Turn is { IsLive: false, HasFinalReply: true, IsReadOnlyConversation: false, SupportsCompletedWebReferences: true } turn &&
        !turn.Record.IsInherited && turn.Record.Execution is not { Status: not ThreadStatus.Completed } &&
        string.Equals(source, turn.AssistantMessage, StringComparison.Ordinal) &&
        string.Equals(source, turn.AssistantDisplayMarkdown, StringComparison.Ordinal);

    private SettledFootnoteOwner? CaptureSettledFootnoteOwner(string source)
    {
        if (!WantsSettledFootnotes(source) || !this.IsAttachedToVisualTree() ||
            Turn is not { } turn || !ReferenceEquals(DataContext, turn) ||
            this.FindAncestorOfType<MessagesTimeline>() is not { } timeline ||
            timeline.DataContext is not MainWindowViewModel { IsStaticPreview: false, IsImportedPreview: false,
                IsViewingNativeAgent: false, IsAssistantProgressHostOpen: true } workspace ||
            workspace.ActiveThread is not { LocalSideChatParentId: null, ImportedConversation: null } thread ||
            timeline.LiveMarkdownDisclosureVisit(turn) is not { } visit)
            return null;
        return new(timeline, workspace, turn, turn.Record, thread.ThreadId, visit, source);
    }

    private static bool SameSettledFootnoteOwner(SettledFootnoteOwner? first, SettledFootnoteOwner? second) =>
        first is null ? second is null : second is not null &&
        ReferenceEquals(first.Timeline, second.Timeline) && ReferenceEquals(first.Workspace, second.Workspace) &&
        ReferenceEquals(first.Turn, second.Turn) && ReferenceEquals(first.Record, second.Record) &&
        first.ThreadId == second.ThreadId && first.Visit == second.Visit && first.Source == second.Source;

    private bool OwnsSettledFootnote(SettledFootnoteOwner owner) =>
        SameSettledFootnoteOwner(owner, _renderedChatFootnoteOwner) &&
        SameSettledFootnoteOwner(owner, CaptureSettledFootnoteOwner(SourceText ?? ""));

    // Attach/turn binding can precede the timeline's visit reset. Only the
    // exact still-mounted body is allowed a fresh render at Loaded priority.
    private void QueueSettledFootnoteOwnerRefresh()
    {
        if (_chatFootnoteRefreshQueued || !EnableSettledChatFootnotes ||
            !this.IsAttachedToVisualTree()) return;
        _chatFootnoteRefreshQueued = true;
        var epoch = _chatFootnoteMount;
        var queuedTurn = Turn;
        var queuedRecord = queuedTurn?.Record;
        var queuedSource = SourceText;
        Dispatcher.UIThread.Post(() =>
        {
            if (epoch != _chatFootnoteMount) return;
            _chatFootnoteRefreshQueued = false;
            if (!ReferenceEquals(Turn, queuedTurn) || !ReferenceEquals(Turn?.Record, queuedRecord) ||
                !string.Equals(SourceText, queuedSource, StringComparison.Ordinal))
            {
                QueueSettledFootnoteOwnerRefresh();
                return;
            }
            RefreshSettledFootnoteOwner();
        }, DispatcherPriority.Loaded);
    }

    internal void RefreshSettledFootnoteOwner()
    {
        if (!this.IsAttachedToVisualTree()) return;
        var source = SourceText ?? "";
        if (SameSettledFootnoteOwner(_renderedChatFootnoteOwner, CaptureSettledFootnoteOwner(source))) return;
        _renderDirty = true;
        _canReusePrefix = false;
        EnsureRendered();
    }

    private void RetireSettledFootnoteOwner()
    {
        _chatFootnoteMount++;
        _chatFootnoteRefreshQueued = false;
        if (_renderedChatFootnoteOwner is null) return;
        _renderedChatFootnoteOwner = null;
        _renderDirty = true;
        _canReusePrefix = false;
    }
}
