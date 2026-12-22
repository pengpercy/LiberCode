using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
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
                Math.Max(block.SelectionStart, block.SelectionEnd) != last || citation?.Serialize() is not { } marker) return;
            menu.Close();
            if (!Current()) return;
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
            if (AssistantQuoteLink.Parse(marker)?.LocateLocal(threadId, turnId, text) is not { } range)
            {
                vm.AttachmentFeedback = missing;
                return;
            }
            if (vm.AttachmentFeedback == missing) vm.AttachmentFeedback = "";
            block.SelectionStart = range.Start;
            block.SelectionEnd = range.End;
            block.BringIntoView(block.TextLayout.HitTestTextPosition(range.Start));
        };
        return WithHeading([new Separator(), copy, locate, comment]);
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
