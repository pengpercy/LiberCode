using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    public static Task<bool> ConfirmAsync(Window owner, string title, string confirm,
        string? detail = null, bool defaultAccept = true)
    {
        var dialog = Create(title, confirm, out var body, out var accept, out var cancel);
        if (detail is not null)
            body.Children.Insert(1, new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap });
        if (!defaultAccept)
        {
            accept.IsDefault = false;
            dialog.Opened += (_, _) => cancel.Focus();
        }
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        return dialog.ShowDialog<bool>(owner);
    }

    public static async Task ShowBlockedWorktreeLayoutAsync(Window owner, string projectName, CancellationToken token)
    {
        if (token.IsCancellationRequested || !owner.IsVisible || !owner.IsActive) return;
        var dialog = Create("工作树创建命令未批准", "继续", out var body, out var accept, out var cancel,
            dialogName: "WorktreeLayoutReview", cancelName: "WorktreeLayoutReviewCancel");
        accept.IsVisible = accept.IsEnabled = accept.IsDefault = false;
        cancel.IsDefault = true;
        body.Children.Insert(1, new TextBlock
        {
            Text = projectName.Length <= 120 ? projectName : projectName[..120],
            TextWrapping = TextWrapping.Wrap
        });
        body.Children.Insert(2, new TextBlock
        {
            Text = UiText.T("请在项目设置中查看工作树创建命令。本次不会发送消息，草稿会保留。"),
            TextWrapping = TextWrapping.Wrap
        });
        dialog.Opened += (_, _) => cancel.Focus();
        cancel.Click += (_, _) => dialog.Close(false);
        var context = owner.DataContext;
        void DismissIfVisible()
        {
            if (dialog.IsVisible) dialog.Close(false);
        }
        void OwnerChanged(object? sender, EventArgs args)
        {
            if (!ReferenceEquals(owner.DataContext, context)) DismissIfVisible();
        }
        owner.DataContextChanged += OwnerChanged;
        using var closed = token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(DismissIfVisible));
        try
        {
            if (!token.IsCancellationRequested && owner.IsVisible && ReferenceEquals(owner.DataContext, context))
                await dialog.ShowDialog<bool>(owner);
        }
        finally { owner.DataContextChanged -= OwnerChanged; }
    }

    public static Task<int?> AskNumberAsync(Window owner, string title)
    {
        var dialog = Create(title, "确认", out var body, out var accept, out var cancel);
        var input = new NumericUpDown { Minimum = 1, Maximum = 10080, Value = 60 };
        body.Children.Insert(1, input);
        accept.Click += (_, _) => dialog.Close((int)(input.Value ?? 60));
        cancel.Click += (_, _) => dialog.Close();
        return dialog.ShowDialog<int?>(owner);
    }

    public static Task<bool> SendThreadMessageAsync(Window owner, string target, Func<string, string?> send)
    {
        var dialog = Create("发送消息到此会话…", "发送", out var body, out var accept, out var cancel);
        var input = new TextBox
        {
            AcceptsReturn = true, MinHeight = 100, MaxHeight = 230, MaxLength = 100_000,
            TextWrapping = TextWrapping.Wrap, PlaceholderText = UiText.T("输入消息")
        };
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap };
        body.Children.Insert(1, new TextBlock { Text = target, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        body.Children.Insert(2, input);
        body.Children.Insert(3, error);
        accept.IsDefault = false;
        accept.IsEnabled = false;
        input.TextChanged += (_, _) => accept.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        accept.Click += (_, _) =>
        {
            var feedback = send(input.Text?.Trim() ?? "");
            if (feedback is null) dialog.Close(true);
            else
            {
                error.Text = feedback;
                error.IsVisible = true;
            }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => input.Focus();
        return dialog.ShowDialog<bool>(owner);
    }

    private static Window Create(string title, string confirm, out StackPanel body, out Button accept, out Button cancel,
        string? dialogName = null, string? acceptName = null, string? cancelName = null)
    {
        accept = new Button { Name = acceptName, Content = UiText.T(confirm), IsDefault = true, Classes = { "primary" } };
        cancel = new Button { Name = cancelName, Content = UiText.T("取消"), IsCancel = true, Classes = { "soft" } };
        body = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = UiText.T(title), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 7,
                    Children = { cancel, accept }
                }
            }
        };
        return new Window
        {
            Name = dialogName,
            Title = UiText.T(title), Width = 340, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, CanResize = false, Content = body
        };
    }
}
