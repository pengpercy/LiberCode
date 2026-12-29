using Avalonia;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public partial class MarkdownBody
{
    private sealed record TypeScriptFence(ChatTurnViewModel Turn, int Line, string Language,
        MarkdownCodeHighlight.TypeScriptDocument Lexer);

    private TypeScriptFence? _previousTypeScriptFence;
    private TypeScriptFence? _currentTypeScriptFence;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _plainPreAttached = true;
        QueueSettledPlainPreRefresh();
        QueueSettledFootnoteOwnerRefresh();
        RefreshSettledFindMark();
        QueueSettledFindMarkRefresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ClearSettledFindMark();
        RetireExplicitBlankDrag();
        RetireSettledPlainPreProjection();
        RetireSettledFootnoteOwner();
        _previousTypeScriptFence = _currentTypeScriptFence = null;
        base.OnDetachedFromVisualTree(e);
    }

    private MarkdownCodeHighlight.TypeScriptDocument? OwnTypeScriptFence(string language, int openingLine, bool? closed)
    {
        if (closed is null || !this.IsAttachedToVisualTree() || InertAttachment || !IsStreamingReply ||
            Turn is not { IsLive: true, IsReadOnlyConversation: false } turn || turn.Record.IsInherited ||
            !(language.Equals("typescript", StringComparison.OrdinalIgnoreCase) ||
              language.Equals("ts", StringComparison.OrdinalIgnoreCase))) return null;
        var lexer = _previousTypeScriptFence is { } previous &&
                    ReferenceEquals(previous.Turn, turn) && previous.Line == openingLine &&
                    string.Equals(language, previous.Language, StringComparison.OrdinalIgnoreCase)
            ? previous.Lexer : new MarkdownCodeHighlight.TypeScriptDocument();
        // At most the last active native fence is retained between renders.
        _currentTypeScriptFence = new(turn, openingLine, language, lexer);
        return lexer;
    }
}

public sealed partial class FindTextBlock
{
    internal MarkdownCodeHighlight.TypeScriptWork? StreamedTypeScriptHighlightWork { get; set; }
}
