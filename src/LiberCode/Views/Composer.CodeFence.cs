using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.Core.Composer;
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
        AddRecommendedPrompts(menu);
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

        var edit = MarkdownCodeFenceEdit.Create(
            MessageInput.Text ?? "", MessageInput.SelectionStart, MessageInput.SelectionEnd, MessageInput.NewLine);

        // Use the TextBox input path used by native paste/replacement so
        // the insertion is recorded as one undoable edit.
        MessageInput.Focus();
        MessageInput.SelectionStart = edit.Start;
        MessageInput.SelectionEnd = edit.End;
        MessageInput.SelectedText = edit.Replacement;
        MessageInput.CaretIndex = edit.ContentEnd;
        MessageInput.SelectionStart = edit.ContentStart;
        MessageInput.SelectionEnd = edit.ContentEnd;
    }
}
