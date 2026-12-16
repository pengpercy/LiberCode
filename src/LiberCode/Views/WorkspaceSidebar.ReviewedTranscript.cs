using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private void AddReviewedTranscriptMenu(ContextMenu menu, MainWindowViewModel workspace, Button rowButton, ThreadRow row)
    {
        var context = rowButton.DataContext;
        var item = new MenuItem
        {
            Name = "AttachReviewedTranscript",
            Header = UiText.IsEnglish ? "Attach reviewed transcript…" : "审阅后附加会话记录…",
            IsEnabled = workspace.CanReviewConversationDraftAttachment(row.Thread)
        };
        item.Click += async (_, _) =>
        {
            if (!ReferenceEquals(Workspace, workspace) || !rowButton.IsAttachedToVisualTree() ||
                !rowButton.IsEffectivelyVisible || !ReferenceEquals(rowButton.DataContext, context) ||
                TopLevel.GetTopLevel(this) is not Window { IsVisible: true } owner ||
                workspace.CaptureReviewedConversationDraftAttachment(row.Thread) is not { } review)
                return;
            try { await ReviewTranscriptAsync(owner, workspace, review); }
            finally { workspace.DiscardReviewedConversationDraftAttachment(review); }
        };
        menu.Items.Add(item);
    }

    private async Task ReviewTranscriptAsync(Window owner, MainWindowViewModel workspace,
        MainWindowViewModel.ReviewedConversationDraftAttachment review)
    {
        var title = UiText.IsEnglish ? "Review transcript attachment" : "审阅会话记录附件";
        var source = UiText.IsEnglish ? "Source conversation" : "来源会话";
        var target = UiText.IsEnglish ? "Destination draft" : "目标草稿";
        var filename = UiText.IsEnglish ? "Attachment name" : "附件名称";
        var preview = new TextBox
        {
            Name = "ReviewedTranscriptText", Text = review.ReviewText, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, Height = 285
        };
        AutomationProperties.SetName(preview, UiText.IsEnglish ? "Exact transcript attachment text" : "附件中的完整会话记录文本");
        var cancel = new Button
        {
            Name = "CancelReviewedTranscript", Content = UiText.T("取消"),
            IsDefault = true, IsCancel = true, Classes = { "ghost" }
        };
        var confirm = new Button
        {
            Name = "ConfirmReviewedTranscript", Content = UiText.IsEnglish ? "Attach to draft" : "附加到草稿",
            Classes = { "primary" }
        };
        var status = new TextBlock { Name = "ReviewedTranscriptStatus", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var dialog = new Window
        {
            Name = "ReviewedTranscriptDialog", Title = title, Width = 560,
            SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 8, Children =
                {
                    Label("ReviewedTranscriptSource", source, review.SourceTitle),
                    Label("ReviewedTranscriptTarget", target, review.TargetTitle),
                    Label("ReviewedTranscriptFileName", filename, review.FileName),
                    new TextBlock
                    {
                        Text = UiText.IsEnglish
                            ? "This attaches the exact text below to the named draft. It does not send a message."
                            : "仅将下方完整文本附加到指定草稿，不会发送消息。",
                        TextWrapping = TextWrapping.Wrap
                    },
                    preview, status,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { cancel, confirm }
                    }
                }
            }
        };
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        bool OwnsDialog() => dialog.IsVisible && owner.IsVisible && !token.IsCancellationRequested &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner) && ReferenceEquals(Workspace, workspace);
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.Opened += (_, _) => cancel.Focus();
        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += async (_, _) =>
        {
            if (!OwnsDialog() || !confirm.IsEnabled) return;
            confirm.IsEnabled = false;
            status.Text = "";
            try
            {
                if (await workspace.CommitReviewedConversationDraftAttachmentAsync(review, token, OwnsDialog))
                {
                    if (dialog.IsVisible) dialog.Close();
                    return;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            if (OwnsDialog()) status.Text = UiText.IsEnglish
                ? "The source or draft is no longer current, or the attachment could not be added. No message was sent."
                : "来源会话或草稿已变更，或无法添加附件。未发送任何消息。";
            // The reviewed offer is one-shot. To retry, open a new review from the source row.
        };
        await dialog.ShowDialog(owner);

        static TextBlock Label(string name, string caption, string value) => new()
        {
            Name = name, Text = $"{caption}: {value}", TextWrapping = TextWrapping.Wrap
        };
    }
}
