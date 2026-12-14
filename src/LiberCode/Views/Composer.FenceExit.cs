using Avalonia.Input;
using Avalonia.Interactivity;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private readonly record struct TypedFence(long Scope, long Visit, long Revision, int Start, int End, char Marker);
    private TypedFence? _typedFence;
    private (TextInputEventArgs Input, TypedFence Next)? _pendingMarker;

    // Let TextBox insert every single marker normally. The two phases of
    // the same routed event distinguish actual typing from pasted/restored
    // text and from deleting a selection, without keeping a draft copy.
    private void ObserveClosingFence()
    {
        MessageInput.AddHandler(TextInputEvent, (_, args) =>
        {
            var prior = _typedFence;
            _typedFence = null;
            _pendingMarker = null;
            if (args.Text is not ("`" or "~") || !HasCollapsedMessageCaret || ImeOwnsEditorKey(Key.None) ||
                !CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
                DataContext is not MainWindowViewModel { IsComposerMenuOpen: false, IsBrowsingComposerHistory: false } vm)
                return;
            var caret = MessageInput.CaretIndex;
            if (caret <= 0 || caret > text.Length ||
                caret < text.Length && text[caret] is not ('\r' or '\n')) return;
            var marker = args.Text[0];
            var start = caret;
            if (text[caret - 1] is not ('\r' or '\n'))
            {
                if (prior is not { } last || last.Marker != marker || !OwnsFence(vm, last)) return;
                start = last.Start;
            }
            _pendingMarker = (args, new(_draftUndoScopeRevision, vm.ComposerDraftVisit,
                _structuredEditRevision, start, caret + 1, marker));
        }, RoutingStrategies.Tunnel);
        MessageInput.AddHandler(TextInputEvent, (_, args) =>
        {
            if (_pendingMarker is not { } candidate || !ReferenceEquals(candidate.Input, args)) return;
            _pendingMarker = null;
            var next = candidate.Next;
            if (MessageInput.Text is { } text && text.Length >= next.End && text[next.End - 1] == next.Marker &&
                next.Revision != _structuredEditRevision && MessageInput.CaretIndex == next.End)
                _typedFence = next with { Revision = _structuredEditRevision };
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        MessageInput.LostFocus += (_, _) => { _typedFence = null; _pendingMarker = null; };
        MessageInput.PastingFromClipboard += (_, _) => _typedFence = null;
    }

    private bool OwnsFence(MainWindowViewModel vm, TypedFence run) =>
        run.Scope == _draftUndoScopeRevision && run.Visit == vm.ComposerDraftVisit &&
        run.Revision == _structuredEditRevision && MessageInput.CaretIndex == run.End &&
        MessageInput.SelectionStart == run.End && MessageInput.SelectionEnd == run.End;

    private bool TryEnterAfterTypedCloser(MainWindowViewModel vm, TypedFence run)
    {
        if (run.End - run.Start < 3 || !OwnsFence(vm, run) || !HasCollapsedMessageCaret || !CanApplyStructuredEdit() ||
            vm.IsComposerMenuOpen || vm.IsBrowsingComposerHistory || vm.HasProviderQuestion ||
            MessageInput.Text is not { } text) return false;

        // A fresh run of markers may close a fence even when the raw draft
        // exceeds the bounded parser's budget. Never fall through to Send:
        // its trim step could accept that very same draft.
        const int limit = ComposerSubmissionValidator.ProviderTurnLimit;
        if (text.Length > limit) return ReportLimit(text.Length - limit);
        if (vm.ComposerText != text ||
            MarkdownFenceExit.AtTypedCloser(text, run.Start, run.End) is not { } edit) return false;
        var length = text.Length + edit.Replacement.Length;
        if (length > limit) return ReportLimit(length - limit);
        var target = edit.Start + edit.Replacement.Length;
        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, target, target);
        return true;

        bool ReportLimit(int excess)
        {
            vm.AttachmentFeedback = string.Format(UiText.T("提示词超出 {0} 个字符（上限 {1}）。请缩短或分开发送。"),
                excess, limit);
            return true;
        }
    }

    private bool TryExitCodeFence()
    {
        if (!CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            MessageInput.SelectionStart != MessageInput.SelectionEnd ||
            MarkdownFenceExit.AtFirstBodyLine(text, MessageInput.CaretIndex) is not { } edit)
            return false;
        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.Start, edit.Start);
        return true;
    }
}
