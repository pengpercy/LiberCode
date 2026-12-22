using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using LiberCode.Core.Orchestration;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Composer;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private long _structuredEditRevision;
    private sealed record PlainPasteMenuOwner(MainWindowViewModel Workspace, TopLevel TopLevel, string Context,
        long Visit, long Revision, string? Text, int SelectionStart, int SelectionEnd);

    private void ConfigureCodeFenceMenu()
    {
        MessageInput.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty || args.Property == TextBox.SelectionStartProperty ||
                args.Property == TextBox.SelectionEndProperty) _structuredEditRevision++;
        };

        var menu = new ContextMenu();
        var cut = Add(MessageInput.Cut, TextBox.CutGesture);
        var copy = Add(MessageInput.Copy, TextBox.CopyGesture);
        var paste = Add(MessageInput.Paste, TextBox.PasteGesture);
        var pasteAsPlainText = new MenuItem { Name = "PasteAsPlainText" };
        menu.Items.Add(pasteAsPlainText);
        PlainPasteMenuOwner? pasteOwner = null;
        long pasteMenuVisit = 0;
        pasteAsPlainText.Click += (_, _) =>
        {
            if (!menu.IsOpen || pasteOwner is not { } owner || !OwnsPlainPaste(owner)) return;
            pasteOwner = null;
            var visit = pasteMenuVisit;
            menu.Close();
            Dispatcher.UIThread.Post(() =>
            {
                if (visit != pasteMenuVisit || menu.IsOpen || !OwnsPlainPaste(owner) ||
                    owner.TopLevel.Clipboard is not { } clipboard) return;
                var focused = owner.TopLevel.FocusManager?.GetFocusedElement();
                if (focused is not null && !ReferenceEquals(focused, MessageInput) &&
                    !ReferenceEquals(focused, pasteAsPlainText) &&
                    !(focused is Visual visual && menu.IsVisualAncestorOf(visual))) return;
                if ((MessageInput.IsFocused || MessageInput.Focus()) && OwnsPlainPaste(owner) &&
                    owner.Workspace.BeginComposerImport() is { } import)
                    _ = PasteFromComposerClipboardAsync(owner.Workspace, import, clipboard, asText: true);
            }, DispatcherPriority.Input);
        };
        menu.Closed += (_, _) => pasteOwner = null;
        var selectAll = Add(MessageInput.SelectAll);
        menu.Items.Add(new Separator());
        var fence = Add(InsertCodeFence);
        fence.Name = "InsertCodeFence";
        var quote = Add(InsertMarkdownQuote);
        quote.Name = "InsertMarkdownQuote";
        var pasteFence = Add(PasteMarkdownCodeBlock);
        pasteFence.Name = "PasteMarkdownCodeBlock";
        (long Visit, long Edit) opened = (-1, -1);
        var copyLink = Add(CopyDraftPromptLink);
        copyLink.Name = "CopyDraftPromptLink";
        var share = Add(ReviewPromptShare);
        share.Name = "ReviewPromptShare";
        AddProjectStashItems(menu);
        AddDraftExchangeItems(menu);
        AddRecommendedPrompts(menu);
        menu.Opening += (_, _) =>
        {
            cut.Header = UiText.T("剪切");
            copy.Header = UiText.T("复制");
            paste.Header = UiText.T("粘贴");
            selectAll.Header = UiText.T("全选");
            fence.Header = UiText.T("插入 Markdown 代码块");
            quote.Header = UiText.T("插入 Markdown 引用");
            pasteFence.Header = UiText.T("粘贴为 Markdown 代码块");
            copyLink.Header = UiText.T("复制提示词链接");
            opened = (_draftUndoScopeRevision, _structuredEditRevision);
            copyLink.IsEnabled = CurrentDraftLink() is not null;
            share.Header = UiText.T("导入提示分享链接");
            cut.IsEnabled = MessageInput.CanCut;
            copy.IsEnabled = MessageInput.CanCopy;
            paste.IsEnabled = MessageInput.CanPaste;
            pasteAsPlainText.Header = UiText.T("粘贴为纯文本");
            pasteMenuVisit++;
            pasteOwner = MessageInput.CanPaste && DataContext is MainWindowViewModel workspace &&
                workspace.ComposerContextId is { } scope && TopLevel.GetTopLevel(this) is { } top
                    ? new(workspace, top, scope, _draftUndoScopeRevision, _structuredEditRevision,
                        MessageInput.Text, MessageInput.SelectionStart, MessageInput.SelectionEnd)
                    : null;
            pasteAsPlainText.IsEnabled = pasteOwner is { } current && OwnsPlainPaste(current);
            selectAll.IsEnabled = !string.IsNullOrEmpty(MessageInput.Text);
            fence.IsEnabled = CanInsertCodeFence();
            quote.IsEnabled = CanApplyStructuredEdit();
            pasteFence.IsEnabled = CanApplyStructuredEdit() && MessageInput.CanPaste;
            share.IsEnabled = CanInsertCodeFence() && (DataContext as MainWindowViewModel)?.PromptShareTargetId is not null;
        };
        MessageInput.ContextMenu = menu;

        bool OwnsPlainPaste(PlainPasteMenuOwner owner) =>
            ReferenceEquals(MessageInput.ContextMenu, menu) && this.IsAttachedToVisualTree() &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner.TopLevel) && ReferenceEquals(DataContext, owner.Workspace) &&
            owner.Context == owner.Workspace.ComposerContextId && owner.Visit == _draftUndoScopeRevision &&
            owner.Revision == _structuredEditRevision && !_undoScopeResetPending &&
            owner.Text == MessageInput.Text && owner.SelectionStart == MessageInput.SelectionStart &&
            owner.SelectionEnd == MessageInput.SelectionEnd && MessageInput.IsEffectivelyVisible &&
            MessageInput.IsEffectivelyEnabled && !MessageInput.IsReadOnly && !ImeOwnsEditorKey(Key.None);

        string? CurrentDraftLink() =>
            opened == (_draftUndoScopeRevision, _structuredEditRevision) && !_undoScopeResetPending &&
            CanInsertCodeFence() && DataContext is MainWindowViewModel { PromptShareTargetId: not null } vm &&
            MessageInput.Text == vm.ComposerText ? PromptShareLink.CreateForDraft(vm.ComposerText) : null;

        async void CopyDraftPromptLink()
        {
            if (CurrentDraftLink() is not { } link ||
                TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            try { await clipboard.SetTextAsync(link); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or NotSupportedException or
                UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException) { }
        }

        MenuItem Add(Action action, Avalonia.Input.KeyGesture? gesture = null)
        {
            var item = new MenuItem { InputGesture = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
    }

    private bool CanInsertCodeFence() => !MessageInput.IsReadOnly &&
        !MessageInput.GetVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => presenter.PreeditText is { Length: > 0 });

    private void InsertCodeFence()
    {
        if (!CanInsertCodeFence()) return;

        var edit = MarkdownCodeFenceEdit.Create(
            MessageInput.Text ?? "", MessageInput.SelectionStart, MessageInput.SelectionEnd, MessageInput.NewLine);

        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.ContentStart, edit.ContentEnd);
    }

    private bool CanApplyStructuredEdit() => CanInsertCodeFence() && !_undoScopeResetPending && MessageInput.IsUndoEnabled;

    private bool TryWrapInlineEmphasis(TextInputEventArgs input)
    {
        if (input.Handled || input.Text is not ("*" or "`") || !MessageInput.IsKeyboardFocusWithin || ImeOwnsEditorKey(Key.None) ||
            !CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            MarkdownInlineEmphasis.WrapTypedSelection(text, MessageInput.SelectionStart, MessageInput.SelectionEnd,
                input.Text[0]) is not { } edit)
            return false;
        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.ContentStart, edit.ContentEnd);
        return true;
    }

    private bool TryShiftCodeIndent(bool outdent)
    {
        if (!CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            text.Length > ComposerSubmissionValidator.ProviderTurnLimit ||
            MarkdownCodeIndentation.Tab(text, MessageInput.SelectionStart, MessageInput.SelectionEnd, outdent) is not { } edit)
            return false;
        if ((edit.Start != edit.End || edit.Replacement.Length != 0) &&
            text.Length - (edit.End - edit.Start) + edit.Replacement.Length <= ComposerSubmissionValidator.ProviderTurnLimit)
            ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.Anchor, edit.Head);
        return true;
    }

    private bool TryIndentCodeNewline()
    {
        if (!CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            MessageInput.SelectionStart != MessageInput.SelectionEnd) return false;
        var caret = MessageInput.CaretIndex;
        if (MarkdownFenceExit.AtTrailingBlankLines(text, caret) is { } exit)
        {
            var target = exit.Start + exit.Replacement.Length;
            ApplyMarkdownEdit(exit.Start, exit.End, exit.Replacement, target, target);
            return true;
        }
        if (caret == text.Length && IsStandaloneTypedLanguageFence(text))
        {
            var newLine = MessageInput.NewLine;
            var close = newLine + newLine + text[..3];
            if (text.Length + close.Length <= ComposerSubmissionValidator.ProviderTurnLimit)
            {
                var inside = caret + newLine.Length;
                ApplyMarkdownEdit(caret, caret, close, inside, inside);
                return true;
            }
        }
        if (MarkdownCodeIndentation.NewLine(text, caret, MessageInput.NewLine) is not { } insert) return false;
        ApplyMarkdownEdit(caret, caret, insert, caret + insert.Length, caret + insert.Length);
        return true;
    }

    // This path is an editor newline, not a send gesture. Only a fresh
    // plain one-line draft can be auto-completed; existing fenced text,
    // selections, richer info strings and prefixes retain their normal edit.
    private static bool IsStandaloneTypedLanguageFence(string text)
    {
        if (text.Length is < 4 or > 35 || text[0] is not ('`' or '~') || text[1] != text[0] || text[2] != text[0] ||
            !char.IsAsciiLetterOrDigit(text[3])) return false;
        foreach (var unit in text.AsSpan(4))
            if (!char.IsAsciiLetterOrDigit(unit) && unit is not ('_' or '+' or '-' or '#' or '.')) return false;
        return true;
    }

    private void InsertMarkdownQuote()
    {
        if (!CanApplyStructuredEdit()) return;
        var edit = MarkdownQuoteEdit.Create(MessageInput.Text ?? "", MessageInput.SelectionStart, MessageInput.SelectionEnd,
            MessageInput.NewLine);
        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.ContentEnd, edit.ContentEnd);
    }

    private async void PasteMarkdownCodeBlock()
    {
        if (!CanApplyStructuredEdit() || DataContext is not MainWindowViewModel workspace ||
            workspace.ComposerContextId is not { } context || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;

        var editRevision = _structuredEditRevision;
        var visit = _draftUndoScopeRevision;
        var text = MessageInput.Text ?? "";
        var start = MessageInput.SelectionStart;
        var end = MessageInput.SelectionEnd;
        var newLine = MessageInput.NewLine;
        try
        {
            // This is an explicitly chosen literal clipboard action. Never inspect
            // HTML, custom references, filenames, or files carried alongside text.
            var pasted = await clipboard.TryGetTextAsync();
            if (pasted is not { Length: > 0 } || !this.IsAttachedToVisualTree() || !ReferenceEquals(DataContext, workspace) ||
                context != workspace.ComposerContextId || editRevision != _structuredEditRevision || visit != _draftUndoScopeRevision ||
                !CanApplyStructuredEdit())
                return;

            const int limit = ComposerSubmissionValidator.ProviderTurnLimit;
            if (pasted.Length > limit)
            {
                ShowLimitFeedback(pasted.Length - limit);
                return;
            }
            if (pasted.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'))) return;
            var edit = MarkdownCodeFenceEdit.CreateForPaste(text, start, end, newLine, pasted);
            var length = (long)text.Length - (edit.End - edit.Start) + edit.Replacement.Length;
            if (length > limit)
            {
                ShowLimitFeedback(length - limit);
                return;
            }
            ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.ContentStart, edit.ContentEnd);

            void ShowLimitFeedback(long excess) => workspace.AttachmentFeedback = string.Format(
                UiText.T("提示词超出 {0} 个字符（上限 {1}）。请缩短或分开发送。"), excess, limit);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            // A busy/unavailable clipboard must not alter the draft.
        }
    }

    private void ApplyMarkdownEdit(int start, int end, string replacement, int contentStart, int contentEnd)
    {
        // One native replacement: preserves TextBox undo/redo and normal binding.
        MessageInput.Focus();
        MessageInput.SelectionStart = start;
        MessageInput.SelectionEnd = end;
        MessageInput.SelectedText = replacement;
        MessageInput.CaretIndex = contentEnd;
        MessageInput.SelectionStart = contentStart;
        MessageInput.SelectionEnd = contentEnd;
    }
}
