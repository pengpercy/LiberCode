using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private long _quoteRequest;

    internal Control[]? QuoteActions(FindTextBlock block, ContextMenu menu)
    {
        var request = ++_quoteRequest;
        if (IsStreamingReply || InertAttachment || Parent is not Border { Name: "SearchAssistantMessage" } frame ||
            Turn is not { } turn || this.FindAncestorOfType<MessagesTimeline>() is not { DataContext: MainWindowViewModel vm } timeline ||
            vm.LoadedQuoteThread(turn) is not { } thread || TopLevel.GetTopLevel(block) is not { } root ||
            SourceText is not { Length: <= AssistantTextSelector.BlockLimit } source) return null;
        var record = turn.Record;
        var visit = vm.ComposerDraftVisit;
        if (!CurrentOwner()) return null;
        var heading = HeadingMarkdownAction(block, menu, root, CurrentOwner);
        if (!ReferenceEquals(SingleSelectableBlock(), block))
            return WithHeading(ParagraphQuoteActions(menu, root, vm, turn, thread.ThreadId, record.TurnId, source, CurrentOwner));
        if (SelectionText(block) is not { } text) return WithHeading(null);

        Control[]? WithHeading(Control[]? actions) => heading is null ? actions :
            actions is null ? [new Separator(), heading] : [.. actions, heading];

        bool Current() => CurrentOwner() && ReferenceEquals(SingleSelectableBlock(), block);
        bool CurrentOwner() => request == _quoteRequest && vm.ComposerDraftVisit == visit &&
            ReferenceEquals(frame.Child, this) && IsEffectivelyVisible &&
            ReferenceEquals(this.FindAncestorOfType<MessagesTimeline>(), timeline) && ReferenceEquals(timeline.DataContext, vm) &&
            ReferenceEquals(TopLevel.GetTopLevel(block), root) && ReferenceEquals(vm.LoadedQuoteThread(turn), thread) &&
            ReferenceEquals(turn.Record, record) && ReferenceEquals(DataContext, turn) && ReferenceEquals(Turn, turn) && ReferenceEquals(_renderedTurn, turn) &&
            source == _renderedSource && source == SourceText && source == turn.AssistantDisplayMarkdown &&
            ReferenceEquals(block.SelectionOwner, this) && !block.IsSelectingText;

        var threadId = thread.ThreadId;
        var turnId = record.TurnId;
        var first = Math.Min(block.SelectionStart, block.SelectionEnd);
        var last = Math.Max(block.SelectionStart, block.SelectionEnd);
        var selected = AssistantTextSelector.Capture(text, first, last);
        var citation = selected is null ? null : new AssistantQuoteLink("local", threadId, turnId, selected);
        var clipboard = root.Clipboard;
        var canCite = selected is { Text.Length: <= 8000 } && citation?.LocateLocal(threadId, turnId, text) == (first, last);
        // Preserve the existing visible citation for comments. Only explicit
        // quote Copy/Locate can use a separately proven literal raw range.
        bool RawCurrent() => Current() && !InsideMarkdownDisclosure && !record.IsInherited && !turn.IsLive &&
            !turn.IsReadOnlyConversation && turn.HasFinalReply && record.Execution is not { Status: not ThreadStatus.Completed } &&
            record.AssistantMarkdown == source && PlainQuoteProjection(block, source, text);
        AssistantQuoteLink? RawCitation() => canCite && selected is not null && RawCurrent() &&
            RawQuotePair(threadId, turnId, source, text, selected, (first, last)) is { } raw
                ? new AssistantQuoteLink("local", threadId, turnId, raw) : null;
        var rawCitation = RawCitation();
        var copy = new MenuItem
        {
            Name = "CopyAssistantQuote", Header = UiText.T("复制引用（含会话和消息 ID 及前后文）"),
            IsEnabled = clipboard is not null && canCite
        };
        var locate = new MenuItem
        {
            Name = "LocateAssistantQuote", Header = UiText.T("在本条回复中定位剪贴板引用"), IsEnabled = clipboard is not null
        };
        var comment = new MenuItem
        {
            Name = "CommentOnAssistantQuote", Header = UiText.T("批注所选文字"), IsEnabled = canCite
        };
        comment.Click += (_, _) =>
        {
            if (!menu.IsOpen || !comment.IsEnabled || !Current() || SelectionText(block) != text ||
                Math.Min(block.SelectionStart, block.SelectionEnd) != first ||
                Math.Max(block.SelectionStart, block.SelectionEnd) != last || citation is null) return;
            menu.Close();
            if (!Current() || !vm.TryOpenCitationComment(turn, citation, text)) return;
            if (root is MainWindow window) window.FindControl<Composer>("ChatComposer")?.FocusCitationCommentEditor(vm);
        };

        copy.Click += async (_, _) =>
        {
            if (clipboard is null || !menu.IsOpen || !copy.IsEnabled || !Current() || SelectionText(block) != text ||
                Math.Min(block.SelectionStart, block.SelectionEnd) != first ||
                Math.Max(block.SelectionStart, block.SelectionEnd) != last || (rawCitation ?? citation)?.Serialize() is not { } marker) return;
            menu.Close();
            if (!Current() || rawCitation is not null && (SelectionText(block) != text ||
                Math.Min(block.SelectionStart, block.SelectionEnd) != first ||
                Math.Max(block.SelectionStart, block.SelectionEnd) != last || RawCitation() != rawCitation)) return;
            var copied = await WindowClipboardWrites.TryCopyTextAsync(root, clipboard, marker);
            if (Current()) vm.ReportResponseCopyResult(copied);
        };
        locate.Click += async (_, _) =>
        {
            // Clipboard contents never activate a link. Only this explicit menu
            // action can read one marker and select literal text in this same block.
            if (clipboard is null || !menu.IsOpen || !Current()) return;
            menu.Close();
            if (!Current() || !block.IsFocused) return;
            var before = (block.SelectionStart, block.SelectionEnd);
            string? marker;
            try { marker = await clipboard.TryGetTextAsync(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or
                UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or OperationCanceledException)
            {
                marker = null;
            }

            if (!Current() || !block.IsFocused || before != (block.SelectionStart, block.SelectionEnd) ||
                SelectionText(block) != text) return;
            var missing = UiText.T("剪贴板引用与本条回复不匹配。");
            var parsed = AssistantQuoteLink.Parse(marker);
            var located = parsed?.LocateLocal(threadId, turnId, text);
            var rawFallback = false;
            if (located is null && parsed is not null && RawCurrent())
            {
                located = LocateRawQuote(parsed, threadId, turnId, source, text);
                rawFallback = located is not null;
            }
            if (located is not { } range)
            {
                vm.AttachmentFeedback = missing;
                return;
            }
            if (vm.AttachmentFeedback == missing) vm.AttachmentFeedback = "";
            // New raw fallback cannot resume through synchronous feedback or
            // selection observers that retire the exact owner or its range.
            if (rawFallback && (!RawCurrent() || !block.IsFocused || before != (block.SelectionStart, block.SelectionEnd))) return;
            block.SelectionStart = range.Start;
            if (rawFallback && (!RawCurrent() || !block.IsFocused ||
                block.SelectionStart != range.Start || block.SelectionEnd != before.Item2)) return;
            block.SelectionEnd = range.End;
            if (rawFallback && (!RawCurrent() || !block.IsFocused ||
                (block.SelectionStart, block.SelectionEnd) != range)) return;
            block.BringIntoView(block.TextLayout.HitTestTextPosition(range.Start));
        };
        return WithHeading([new Separator(), copy, locate, comment]);
    }

    // Bounded literal single-prose projection only. The renderer already
    // trims each line; accept ordinary nonblank lines with at most three
    // leading ASCII spaces on continuation lines, never other edge whitespace,
    // bare CR, control characters, rich markup, or a different rendered value.
    private static string? PlainMultilineQuoteText(string raw)
    {
        if (raw.Length > AssistantTextSelector.BlockLimit || !raw.Contains("\r\n ", StringComparison.Ordinal)) return null;
        var lines = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length is < 2 or > 64) return null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0 || line.Any(char.IsControl) || char.IsWhiteSpace(line[^1])) return null;
            var trimmed = line.TrimStart(' ');
            var indent = line.Length - trimmed.Length;
            if (trimmed.Length == 0 || indent > 3 || i == 0 && indent != 0 ||
                char.IsWhiteSpace(trimmed[0])) return null;
            lines[i] = trimmed;
        }
        return string.Join('\n', lines);
    }

    private static bool PlainQuoteProjection(FindTextBlock block, string raw, string visible) =>
        block.Classes.Contains("markdownProse") && !block.Classes.Contains("markdownDisplayMath") &&
        !block.IsSourceLine && block.SelectionListMarker is null &&
        block.Inlines is { Count: 1 } runs && runs[0] is Run { Text: var run } && run == visible &&
        block.TextLength == visible.Length && PlainMultilineQuoteText(raw) == visible;

    // Both existing canonical locators must independently identify the same
    // physical ranges. Equal normalized offsets and context rule out an
    // approximate or ambiguous relocation; raw is never a new authority.
    private static AssistantTextSelector? RawQuotePair(string threadId, string turnId, string raw, string visible,
        AssistantTextSelector shown, (int Start, int End) visibleRange)
    {
        var shownLink = new AssistantQuoteLink("local", threadId, turnId, shown);
        if (shownLink.LocateLocal(threadId, turnId, visible) != visibleRange ||
            shown.LocateSelection(raw) is not { } rawRange ||
            AssistantTextSelector.Capture(raw, rawRange.Start, rawRange.End) is not { } original ||
            (original with { Text = shown.Text }) != shown || PlainMultilineQuoteText(original.Text) != shown.Text ||
            original.LocateSelection(visible) != visibleRange) return null;
        var rawLink = new AssistantQuoteLink("local", threadId, turnId, original);
        return rawLink.Serialize() is not null && rawLink.LocateLocal(threadId, turnId, raw) == rawRange ? original : null;
    }

    private static (int Start, int End)? LocateRawQuote(AssistantQuoteLink parsed, string threadId, string turnId,
        string raw, string visible)
    {
        if (parsed.LocateLocal(threadId, turnId, raw) is not { } rawRange ||
            AssistantTextSelector.Capture(raw, rawRange.Start, rawRange.End) is not { } original ||
            original.LocateSelection(visible) is not { } range ||
            AssistantTextSelector.Capture(visible, range.Start, range.End) is not { } shown ||
            RawQuotePair(threadId, turnId, raw, visible, shown, range) != original) return null;
        return range;
    }

    private Control[]? ParagraphQuoteActions(ContextMenu menu, TopLevel root, MainWindowViewModel vm,
        ChatTurnViewModel turn, string threadId, string turnId, string source, Func<bool> currentOwner)
    {
        if (root is not MainWindow window ||
            !AssistantCitationPassages.TryExtract(source, out var passages) || passages.Count is < 2 or > 24 ||
            _renderedBody is not { } body || _findBlocks.Count != passages.Count)
            return null;
        var normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        // Only literal paragraphs with an exact one-to-one visible mapping are
        // eligible. A rich block, clipped text, or remount cannot redirect a quote.
        var blocks = _findBlocks.ToArray();
        if (!CurrentParagraphs()) return null;
        var chooser = new MenuItem { Name = "ChooseAssistantQuotePassage", Header = UiText.T("选择段落批注") };
        foreach (var passage in passages)
        {
            var selector = AssistantTextSelector.Capture(normalized, passage.Start, passage.End);
            if (selector is null || selector.Text != passage.Text) return null;
            var citation = new AssistantQuoteLink("local", threadId, turnId, selector);
            if (citation.LocateLocal(threadId, turnId, normalized) != (passage.Start, passage.End) ||
                citation.Serialize() is null)
                return null;
            var choice = new MenuItem { Name = "AssistantQuotePassage", Header = passage.Text };
            choice.Click += (_, _) =>
            {
                if (!menu.IsOpen || !CurrentParagraphs()) return;
                menu.Close();
                if (CurrentParagraphs() && vm.TryOpenCitationComment(turn, citation, normalized))
                    window.FindControl<Composer>("ChatComposer")?.FocusCitationCommentEditor(vm);
            };
            chooser.Items.Add(choice);
        }
        return [new Separator(), chooser];

        bool CurrentParagraphs()
        {
            if (!currentOwner() || !ReferenceEquals(body, _renderedBody) || body.Children.Count != blocks.Length ||
                _findBlocks.Count != blocks.Length)
                return false;
            for (var i = 0; i < blocks.Length; i++)
            {
                var block = blocks[i];
                if (!block.IsEffectivelyVisible || !ReferenceEquals(block, body.Children[i]) ||
                    !ReferenceEquals(block, _findBlocks[i]) || !block.Classes.Contains("markdownProse") ||
                    block.Classes.Contains("markdownDisplayMath") || block.SelectionListMarker is not null ||
                    SelectionText(block) != passages[i].Text)
                    return false;
            }
            return true;
        }
    }
}
