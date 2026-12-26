using Avalonia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<bool> EnableSettledChatPlainPreProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(EnableSettledChatPlainPre));

    public static readonly StyledProperty<ChatTurnRecord?> SettledChatPlainPreRecordProperty =
        AvaloniaProperty.Register<MarkdownBody, ChatTurnRecord?>(nameof(SettledChatPlainPreRecord));

    public bool EnableSettledChatPlainPre
    {
        get => GetValue(EnableSettledChatPlainPreProperty);
        set => SetValue(EnableSettledChatPlainPreProperty, value);
    }

    // An exact history revision can keep identical source/HasFinalReply and
    // change completion/inheritance eligibility. Bind the record separately.
    public ChatTurnRecord? SettledChatPlainPreRecord
    {
        get => GetValue(SettledChatPlainPreRecordProperty);
        set => SetValue(SettledChatPlainPreRecordProperty, value);
    }

    private string? _renderedPlainPre;
    private bool _plainPreAttached, _plainPreRefreshQueued;
    private long _plainPreMount;

    private string? ReadSettledPlainPre(string source)
    {
        if (!EnableSettledChatPlainPre || Name != "SettledAssistantMessage" || !_plainPreAttached ||
            !this.IsAttachedToVisualTree() || IsStreamingReply || InertAttachment || InsideMarkdownDisclosure ||
            Turn is not { IsLive: false, HasFinalReply: true, IsReadOnlyConversation: false } turn ||
            !ReferenceEquals(DataContext, turn) || SettledChatPlainPreRecord is not { } record ||
            !ReferenceEquals(turn.Record, record) || source != turn.AssistantDisplayMarkdown ||
            !PlainPreTranscript.HasExactRecordSource(record, source) ||
            !PlainPreTranscript.TryRead(source, out var literal) ||
            this.FindAncestorOfType<MessagesTimeline>() is not { } timeline ||
            timeline.DataContext is not MainWindowViewModel { SupportsLiteralPreTranscript: true } workspace ||
            timeline.LiveMarkdownDisclosureVisit(turn) is null ||
            workspace.ActiveThread is not { } thread ||
            !thread.Turns.Any(current => current.TurnId == record.TurnId && current == record))
            return null;
        return literal;
    }

    private void QueueSettledPlainPreRefresh()
    {
        if (!_plainPreAttached || _plainPreRefreshQueued || !EnableSettledChatPlainPre && _renderedPlainPre is null) return;
        _plainPreRefreshQueued = true;
        var epoch = _plainPreMount;
        Dispatcher.UIThread.Post(() =>
        {
            if (epoch != _plainPreMount) return;
            _plainPreRefreshQueued = false;
            RefreshSettledPlainPreProjection();
        }, DispatcherPriority.Loaded);
    }

    // The timeline calls this again once the current mounted visit is ready.
    // Pure display reevaluation only; no former owner can grant it a new action.
    internal void RefreshSettledPlainPreProjection()
    {
        if (!_plainPreAttached || _renderedPlainPre == ReadSettledPlainPre(SourceText ?? "")) return;
        _renderDirty = true;
        _canReusePrefix = false;
        if (IsVisible) EnsureRendered();
    }

    private void RetireSettledPlainPreProjection()
    {
        _plainPreAttached = false;
        _plainPreMount++;
        _plainPreRefreshQueued = false;
        if (_renderedPlainPre is null) return;
        _renderDirty = true;
        _canReusePrefix = false;
    }
}
