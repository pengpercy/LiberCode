using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private void ConfigureCodeFenceMenu()
    {
        var menu = new ContextMenu();
        var cut = Add(MessageInput.Cut, TextBox.CutGesture);
        var copy = Add(MessageInput.Copy, TextBox.CopyGesture);
        var paste = Add(MessageInput.Paste, TextBox.PasteGesture);
        var selectAll = Add(MessageInput.SelectAll);
        menu.Items.Add(new Separator());
        var fence = Add(InsertCodeFence);
        fence.Name = "InsertCodeFence";
        var share = Add(ReviewPromptShare);
        share.Name = "ReviewPromptShare";
        menu.Opening += (_, _) =>
        {
            cut.Header = UiText.T("剪切");
            copy.Header = UiText.T("复制");
            paste.Header = UiText.T("粘贴");
            selectAll.Header = UiText.T("全选");
            fence.Header = UiText.T("插入 Markdown 代码块");
            share.Header = UiText.T("导入提示分享链接");
            cut.IsEnabled = MessageInput.CanCut;
            copy.IsEnabled = MessageInput.CanCopy;
            paste.IsEnabled = MessageInput.CanPaste;
            selectAll.IsEnabled = !string.IsNullOrEmpty(MessageInput.Text);
            fence.IsEnabled = CanInsertCodeFence();
            share.IsEnabled = CanInsertCodeFence() && (DataContext as MainWindowViewModel)?.PromptShareTargetId is not null;
        };
        MessageInput.ContextMenu = menu;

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

        var text = MessageInput.Text ?? "";
        var start = Math.Min(MessageInput.SelectionStart, MessageInput.SelectionEnd);
        var end = Math.Max(MessageInput.SelectionStart, MessageInput.SelectionEnd);
        // TextBox indexes are UTF-16 offsets, and an externally set selection
        // can bisect a Windows newline. Treat CRLF as one line boundary.
        if (start == end && SplitsCrLf(text, start))
            start = ++end;
        else
        {
            if (SplitsCrLf(text, start)) start--;
            if (SplitsCrLf(text, end)) end++;
        }
        var selected = text[start..end];
        // Keep the existing draft's line endings even if the editor's
        // default differs (for example, an LF draft opened on Windows).
        var eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" :
            text.Contains('\n') ? "\n" : text.Contains('\r') ? "\r" : MessageInput.NewLine;
        var fence = GetCodeFence(selected);
        var leading = start > 0 && text[start - 1] is not ('\r' or '\n') ? eol : "";
        var trailing = end < text.Length && text[end] is not ('\r' or '\n') ? eol : "";
        var beforeClosing = selected.EndsWith('\n') || selected.EndsWith('\r') ? "" : eol;
        var contentStart = start + leading.Length + fence.Length + eol.Length;

        // Use the TextBox input path used by native paste/replacement so
        // the insertion is recorded as one undoable edit.
        MessageInput.Focus();
        MessageInput.SelectionStart = start;
        MessageInput.SelectionEnd = end;
        MessageInput.SelectedText = leading + fence + eol + selected + beforeClosing + fence + trailing;
        MessageInput.CaretIndex = contentStart + selected.Length;
        MessageInput.SelectionStart = contentStart;
        MessageInput.SelectionEnd = contentStart + selected.Length;
    }

    private static bool SplitsCrLf(string text, int offset) =>
        offset > 0 && offset < text.Length && text[offset - 1] == '\r' && text[offset] == '\n';

    private static string GetCodeFence(string selected)
    {
        var longest = 0;
        var run = 0;
        foreach (var character in selected)
        {
            run = character == '`' ? run + 1 : 0;
            longest = Math.Max(run, longest);
        }
        return new string('`', Math.Max(3, longest + 1));
    }
}
