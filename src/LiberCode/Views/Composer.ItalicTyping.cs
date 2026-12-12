using Avalonia.Input;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private sealed record ItalicTypingRun(MainWindowViewModel Workspace, string Context, long Visit,
        long Revision, int Caret, int? ClosingMarker);
    private ItalicTypingRun? _italicTypingRun;

    private bool TryToggleItalicTyping(MainWindowViewModel workspace, KeyEventArgs key)
    {
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (key.Key != Key.I || key.KeyModifiers != modifier || !MessageInput.IsKeyboardFocusWithin ||
            workspace.IsBrowsingComposerHistory || workspace.IsComposerMenuOpen || !CanApplyStructuredEdit() ||
            MessageInput.SelectionStart != MessageInput.SelectionEnd || workspace.ComposerContextId is not { } context)
            return false;

        if (CurrentItalicTypingRun() is { } active)
        {
            FinishItalicTyping(active);
            return true;
        }

        var text = MessageInput.Text ?? "";
        var caret = MessageInput.CaretIndex;
        if ((uint)caret > (uint)text.Length ||
            MarkdownInlineEmphasis.WrapSelection(text.Insert(caret, "a"), caret, caret + 1) is not { } candidate ||
            candidate.Start != caret || candidate.End != caret + 1)
            return false;

        _italicTypingRun = new(workspace, context, _draftUndoScopeRevision, _structuredEditRevision, caret, null);
        return true;
    }

    private bool TryTypeItalicText(TextInputEventArgs input)
    {
        if (input.Handled || !MessageInput.IsKeyboardFocusWithin || ImeOwnsEditorKey(Key.None) ||
            CurrentItalicTypingRun() is not { } active || input.Text is not { Length: > 0 } incoming)
            return false;

        var text = MessageInput.Text ?? "";
        if (incoming.All(ch => ch == ' ') && (long)text.Length + incoming.Length <= ComposerSubmissionValidator.ProviderTurnLimit)
        {
            // Keep trailing spaces outside the closing marker. When the next
            // word arrives they can become part of the marked range, with no
            // unbalanced interval in the draft being autosaved.
            var spaceAt = active.ClosingMarker == active.Caret ? active.Caret + 1 : active.Caret;
            var afterSpace = spaceAt + incoming.Length;
            ApplyMarkdownEdit(spaceAt, spaceAt, incoming, afterSpace, afterSpace);
            _italicTypingRun = active with { Caret = afterSpace, Revision = _structuredEditRevision };
            return true;
        }
        // Leave selection/clipboard, control input and Markdown syntax native.
        if (char.IsWhiteSpace(incoming[0]) || char.IsWhiteSpace(incoming[^1]) ||
            incoming.AsSpan().ContainsAny("*`") || incoming.Any(char.IsControl) ||
            (long)text.Length + incoming.Length + (active.ClosingMarker is null ? 2 : 0) > ComposerSubmissionValidator.ProviderTurnLimit)
        {
            FinishItalicTyping(active);
            return false;
        }

        var at = active.Caret;
        int next;
        if (active.ClosingMarker is { } close)
        {
            if (at == close)
            {
                next = at + incoming.Length;
                ApplyMarkdownEdit(at, at, incoming, next, next);
            }
            else
            {
                next = at + incoming.Length - 1;
                ApplyMarkdownEdit(close, at, text[(close + 1)..at] + incoming + "*", next, next);
            }
        }
        else
        {
            var projected = text.Insert(at, incoming);
            var edit = MarkdownInlineEmphasis.WrapSelection(projected, at, at + incoming.Length);
            if (edit is null || edit.Start != at || edit.End != at + incoming.Length)
            {
                FinishItalicTyping(active);
                return false;
            }

            next = edit.ContentEnd;
            ApplyMarkdownEdit(at, at, edit.Replacement, next, next);
        }

        _italicTypingRun = active with { Caret = next, Revision = _structuredEditRevision, ClosingMarker = next };
        return true;
    }

    private ItalicTypingRun? CurrentItalicTypingRun()
    {
        if (_italicTypingRun is { } run && ReferenceEquals(DataContext, run.Workspace) &&
            run.Workspace.ComposerContextId == run.Context && !run.Workspace.IsBrowsingComposerHistory &&
            run.Visit == _draftUndoScopeRevision && run.Revision == _structuredEditRevision &&
            MessageInput.CaretIndex == run.Caret && MessageInput.SelectionStart == run.Caret &&
            MessageInput.SelectionEnd == run.Caret && CanApplyStructuredEdit() &&
            (run.ClosingMarker is null || run.ClosingMarker is { } close && MessageInput.Text is { } body &&
                close <= run.Caret && close < body.Length && body[close] == '*'))
            return run;

        _italicTypingRun = null;
        return null;
    }

    private void FinishItalicTyping(ItalicTypingRun run)
    {
        _italicTypingRun = null;
        if (run.ClosingMarker != run.Caret) return;
        // Leaving the run only moves the native caret; it does not add an undo
        // step or disturb the already-balanced markdown in the authored draft.
        MessageInput.CaretIndex = run.Caret + 1;
        MessageInput.SelectionStart = run.Caret + 1;
        MessageInput.SelectionEnd = run.Caret + 1;
    }
}
