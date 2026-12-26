using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<bool> EnableSettledChatDataPngProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(EnableSettledChatDataPng));
    public bool EnableSettledChatDataPng
    {
        get => GetValue(EnableSettledChatDataPngProperty);
        set => SetValue(EnableSettledChatDataPngProperty, value);
    }
    private readonly List<ChatLiteralPngSlot> _chatDataPngSlots = [];
    private int _chatDataPngAttempts;
    private bool _chatDataPngNeedsRebuild;

    private void RetireChatDataPngs()
    {
        if (_chatDataPngSlots.Count == 0) return;
        foreach (var slot in _chatDataPngSlots) slot.Retire();
        _chatDataPngSlots.Clear();
        _chatDataPngNeedsRebuild = true;
        _canReusePrefix = false;
    }
    private bool ResetChatDataPngRender(string source)
    {
        var force = _chatDataPngNeedsRebuild || _chatDataPngSlots.Count != 0 ||
            EnableSettledChatDataPng && (source.Contains("data:", StringComparison.OrdinalIgnoreCase) ||
                _renderedSource.Contains("data:", StringComparison.OrdinalIgnoreCase));
        RetireChatDataPngs();
        _chatDataPngNeedsRebuild = false;
        _chatDataPngAttempts = 0;
        return force;
    }

    // Only raw top-level standalone lines in the opted-in settled main
    // assistant body; no inline, quoted, generated/rewritten, or live content.
    private Control? TryBuildSettledChatDataPng(string rawLine, string alt, string target, string source)
    {
        if (!EnableSettledChatDataPng || Name != "SettledAssistantMessage" || InertAttachment || InsideMarkdownDisclosure || IsStreamingReply ||
            source.Length > ChatLiteralDataPng.MaximumSource ||
            !target.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            ++_chatDataPngAttempts > 2 ||
            !target.StartsWith(ChatLiteralDataPng.Prefix, StringComparison.Ordinal) ||
            target.Length > ChatLiteralDataPng.Prefix.Length + ChatLiteralDataPng.MaximumEncoded ||
            alt.Length is 0 or > 128 || alt.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not (' ' or '_' or '-' or '.')) ||
            rawLine != "![" + alt + "](" + target + ")" ||
            Turn is not { IsLive: false, HasFinalReply: true, IsReadOnlyConversation: false, Record.IsInherited: false,
                Record.Execution: { Started: true, Status: ThreadStatus.Completed }, SupportsCompletedWebReferences: true } owner ||
            source != (owner.Record.WorkLog?.FinalMarkdown ?? owner.Record.AssistantMarkdown) ||
            source != owner.AssistantDisplayMarkdown) return null;
        var record = owner.Record;
        bool Owns() => EnableSettledChatDataPng && !IsStreamingReply && !InertAttachment &&
            this.IsAttachedToVisualTree() && IsEffectivelyVisible && ReferenceEquals(Turn, owner) &&
            ReferenceEquals(owner.Record, record) && !owner.IsLive && owner.HasFinalReply &&
            SourceText == source && owner.AssistantDisplayMarkdown == source &&
            this.FindAncestorOfType<MessagesTimeline>()?.DataContext is MainWindowViewModel workspace &&
            !workspace.IsImportedPreview && !workspace.IsViewingNativeAgent && workspace.IsAssistantProgressHostOpen &&
            ReferenceEquals(DataContext, owner) &&
            workspace.ActiveThread is { LocalSideChatParentId: null, ImportedConversation: null } thread &&
            thread.Turns.Any(turn => turn.TurnId == record.TurnId && !turn.IsInherited &&
                turn.Execution is { Started: true, Status: ThreadStatus.Completed } &&
                (turn.WorkLog?.FinalMarkdown ?? turn.AssistantMarkdown) == source) &&
            workspace.ActiveTurns.Contains(owner);
        void RecordReplaced()
        {
            if (!ReferenceEquals(Turn, owner) || ReferenceEquals(owner.Record, record) || SourceText != source ||
                !this.IsAttachedToVisualTree() || !EnableSettledChatDataPng || _chatDataPngSlots.Count == 0) return;
            RetireChatDataPngs();
            _renderDirty = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(Turn, owner) && SourceText == source && this.IsAttachedToVisualTree() && IsVisible)
                    EnsureRendered();
            }, DispatcherPriority.Loaded);
        }
        var slot = new ChatLiteralPngSlot(target, alt, $"{alt}（{UiText.T("图片不可用")}）", owner, Owns, RecordReplaced);
        _chatDataPngSlots.Add(slot);
        return slot;
    }
}
