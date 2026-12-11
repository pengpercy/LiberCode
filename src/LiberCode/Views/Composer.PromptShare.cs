using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LiberCode.Core.Composer;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private async void ReviewPromptShare()
    {
        if (!CanInsertCodeFence() || DataContext is not MainWindowViewModel workspace ||
            workspace.PromptShareTargetId is not { } target || TopLevel.GetTopLevel(this) is not Window owner)
            return;

        await ShowPromptShareReviewAsync<PromptShareDraftReview>(owner,
            pasted => PromptShareDraftReview.Prepare(target, pasted), review => review.Preview,
            review => ReferenceEquals(DataContext, workspace) && CanInsertCodeFence()
                ? workspace.ApplyComposerPromptShare(review) : PromptShareDraftStatus.DestinationChanged);
    }

    internal static async Task ShowPromptShareReviewAsync<T>(Window owner,
        Func<string?, (T? Review, PromptSharePreviewError Error)> prepare, Func<T, PromptSharePreview> show,
        Func<T, PromptShareDraftStatus> applyReview) where T : class
    {
        T? reviewed = null;
        string? reviewedLink = null;
        var link = new TextBox
        {
            Name = "PromptShareLink", PlaceholderText = UiText.T("粘贴提示分享链接"),
            MaxLength = PromptSharePreviewParser.MaximumLinkLength + 1
        };
        AutomationProperties.SetName(link, UiText.T("粘贴提示分享链接"));
        var heading = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var body = new TextBox
        {
            Name = "PromptShareBody", TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, IsReadOnly = true,
            MinHeight = 100, MaxHeight = 180, IsVisible = false
        };
        AutomationProperties.SetName(body, UiText.T("分享提示正文预览"));
        var notice = new TextBlock { Name = "PromptShareNotice", TextWrapping = TextWrapping.Wrap };
        var preview = new Button { Name = "PromptSharePreview", Content = UiText.T("预览提示") };
        var apply = new Button { Name = "PromptShareApply", Content = UiText.T("填入草稿"), IsEnabled = false };
        var cancel = new Button { Name = "PromptShareCancel", Content = UiText.T("取消") };
        var dialog = new Window
        {
            Title = UiText.T("导入提示分享链接"), Width = 530, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = UiText.T("仅在本机预览。填入空白草稿不会发送提示。"),
                        TextWrapping = TextWrapping.Wrap
                    },
                    link, heading, body, notice,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { cancel, preview, apply }
                    }
                }
            }
        };

        link.TextChanged += (_, _) =>
        {
            reviewed = null;
            reviewedLink = null;
            apply.IsEnabled = false;
            heading.IsVisible = body.IsVisible = false;
            heading.Text = body.Text = notice.Text = "";
        };
        preview.Click += (_, _) =>
        {
            var pasted = link.Text;
            var (review, error) = prepare(pasted);
            reviewed = review;
            reviewedLink = pasted;
            apply.IsEnabled = heading.IsVisible = body.IsVisible = review is not null;
            var text = review is not null ? show(review) : null;
            heading.Text = text?.Title ?? "";
            body.Text = text?.Body ?? "";
            notice.Text = review is null ? UiText.T(error switch
            {
                PromptSharePreviewError.TooLong => "分享链接或提示内容过长。",
                PromptSharePreviewError.HiddenOnly => "提示仅含不可见字符，未进行导入。",
                _ => "无法读取此提示分享链接。"
            }) : text is { RemovedHiddenCharacters: > 0 }
                ? UiText.T("已移除不可见字符，请核对实际将填入的内容。") : "";
        };
        apply.Click += (_, _) =>
        {
            if (reviewed is not { } review || !string.Equals(reviewedLink, link.Text, StringComparison.Ordinal)) return;
            var status = applyReview(review);
            if (status == PromptShareDraftStatus.Applied)
            {
                dialog.Close();
                return;
            }
            notice.Text = UiText.T(status switch
            {
                PromptShareDraftStatus.DraftOccupied => "当前草稿有内容，未覆盖。",
                PromptShareDraftStatus.DestinationChanged => "原草稿已不可用或已切换，未导入。",
                _ => "未能保存到空白草稿；现有草稿未改动。"
            });
        };
        dialog.Opened += (_, _) => link.Focus();
        cancel.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, args) => { if (args.Key == Key.Escape) dialog.Close(); };
        await dialog.ShowDialog(owner);
    }
}
