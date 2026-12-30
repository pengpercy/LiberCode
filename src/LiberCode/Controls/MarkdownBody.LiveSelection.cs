using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private sealed record LiveSelection(TopLevel Root, MessagesTimeline Timeline, MainWindowViewModel Workspace,
        string ThreadId, ChatTurnViewModel Turn, FindTextBlock Original, bool Code, bool Backwards,
        AssistantTextSelector Selector);

    private LiveSelection? CaptureLiveSelection()
    {
        if (!IsStreamingReply || !_renderedStreamingReply || !IsKeyboardFocusWithin || !IsEffectivelyVisible ||
            _renderedSource.Length > AssistantTextSelector.BlockLimit ||
            SourceText is not { Length: <= AssistantTextSelector.BlockLimit } ||
            Turn is not { IsLive: true } turn || !ReferenceEquals(turn, _renderedTurn) ||
            !ReferenceEquals(turn, DataContext) || turn.PresentedStreamingText != SourceText ||
            this.FindAncestorOfType<MessagesTimeline>() is not { DataContext: MainWindowViewModel workspace } timeline ||
            workspace.ActiveThread is not { } thread || !workspace.ActiveTurns.Contains(turn) ||
            TopLevel.GetTopLevel(this) is not { } root ||
            SingleSelectableBlock() is not { IsFocused: true, CanCopy: true, IsSelectingText: false } block ||
            block.ContextMenu?.IsOpen == true || SelectionText(block) is not { } original) return null;
        var start = block.SelectionStart;
        var end = block.SelectionEnd;
        var selector = AssistantTextSelector.Capture(original, Math.Min(start, end), Math.Max(start, end));
        return selector is null ? null : new(root, timeline, workspace, thread.ThreadId, turn, block,
            block.Classes.Contains("markdownCodeText"), start > end, selector);
    }

    private FindTextBlock? SingleSelectableBlock()
    {
        if (HasBlockSelection || _renderedBody?.Children.Count != 1 || _findBlocks.Count != 1) return null;
        var block = _findBlocks[0];
        if (!block.IsEffectivelyVisible || block.SelectionListMarker is not null ||
            !block.Classes.Contains("markdownCodeText") &&
            (!block.Classes.Contains("markdownProse") || !ReferenceEquals(_renderedBody.Children[0], block))) return null;
        return block;
    }

    private static string? SelectionText(FindTextBlock block)
    {
        if (block.Inlines is not { Count: > 0 } runs)
            return block.Text is { Length: <= AssistantTextSelector.BlockLimit } plain ? plain : null;
        var length = 0;
        string? single = null;
        foreach (var inline in runs)
        {
            if (inline is not Run { Text: { } text } || text.Length > AssistantTextSelector.BlockLimit - length)
                return null;
            length += text.Length;
            single = text;
        }
        if (runs.Count == 1) return single;
        return string.Create(length, runs, static (output, parts) =>
        {
            foreach (var part in parts)
            {
                var text = ((Run)part).Text!;
                text.AsSpan().CopyTo(output);
                output = output[text.Length..];
            }
        });
    }

    private void RestoreLiveSelection(LiveSelection held)
    {
        // Unlike prose, a new fenced block lives inside a templated scroller.
        // Realize just its presenter now, before checking focus and ownership,
        // rather than posting a focus request that could outlive the selection.
        if (held.Code && _findBlocks is [var code] && code.Classes.Contains("markdownCodeText") &&
            !code.IsAttachedToVisualTree() && _renderedBody?.Children is [var card] &&
            card.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => ReferenceEquals(s.Content, code)) is { } scroll)
        {
            scroll.ApplyTemplate();
            scroll.Presenter?.ApplyTemplate();
        }

        // Only the synchronous replacement may take over after the old block
        // detached. Never queue a later focus request over the user's next action.
        if (held.Original.IsAttachedToVisualTree() || !IsEffectivelyVisible || !IsStreamingReply ||
            !ReferenceEquals(Turn, held.Turn) || !ReferenceEquals(DataContext, held.Turn) ||
            !held.Turn.IsLive || held.Turn.PresentedStreamingText != SourceText || SourceText != _renderedSource ||
            !ReferenceEquals(held.Timeline, this.FindAncestorOfType<MessagesTimeline>()) ||
            !ReferenceEquals(held.Timeline.DataContext, held.Workspace) ||
            held.Workspace.ActiveThread?.ThreadId != held.ThreadId || !held.Workspace.ActiveTurns.Contains(held.Turn) ||
            SingleSelectableBlock() is not { } block || held.Code != block.Classes.Contains("markdownCodeText") ||
            !ReferenceEquals(TopLevel.GetTopLevel(block), held.Root) ||
            held.Root.FocusManager?.GetFocusedElement() is not null ||
            SelectionText(block) is not { } current || held.Selector.LocateSelection(current) is not { } range ||
            !block.Focus(NavigationMethod.Unspecified) || !block.IsFocused ||
            !ReferenceEquals(SingleSelectableBlock(), block) || !ReferenceEquals(Turn, held.Turn)) return;
        block.SetCurrentValue(SelectableTextBlock.SelectionStartProperty, held.Backwards ? range.End : range.Start);
        block.SetCurrentValue(SelectableTextBlock.SelectionEndProperty, held.Backwards ? range.Start : range.End);
    }
}
