using System.Data.Common;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    public static Task EditThreadTagsAsync(Window owner, Func<IReadOnlyList<string>> read,
        Func<string?, bool, ThreadTagChange> set)
    {
        var dialog = Create("管理会话标签…", "添加标签", out var body, out var add, out var close);
        close.Content = UiText.T("关闭");
        close.Click += (_, _) => dialog.Close();

        var list = new ListBox { MaxHeight = 168, MinHeight = 42 };
        AutomationProperties.SetName(list, UiText.T("当前会话标签"));
        var remove = new Button { Content = UiText.T("移除所选标签"), Classes = { "soft" } };
        var input = new TextBox { PlaceholderText = UiText.T("新标签") };
        AutomationProperties.SetName(input, UiText.T("新标签"));
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        body.Children.Insert(1, list);
        body.Children.Insert(2, remove);
        body.Children.Insert(3, input);
        body.Children.Insert(4, feedback);

        void ShowFeedback(string? message)
        {
            feedback.Text = message is null ? null : UiText.T(message);
            feedback.IsVisible = message is not null;
        }

        var available = true;
        var busy = true;
        void UpdateButtons()
        {
            add.IsEnabled = available && !busy && !string.IsNullOrWhiteSpace(input.Text);
            remove.IsEnabled = available && !busy && list.SelectedItem is string;
        }

        async Task<bool> ReloadAsync()
        {
            try
            {
                list.ItemsSource = await Task.Run(read);
                return true;
            }
            catch (DbException)
            {
                ShowFeedback("无法读取会话标签");
                return false;
            }
        }

        async Task ApplyAsync(string? tag, bool tagged)
        {
            if (busy || !available) return;
            busy = true;
            input.IsEnabled = false;
            UpdateButtons();
            try
            {
                switch (await Task.Run(() => set(tag, tagged)))
                {
                    case ThreadTagChange.InvalidTag:
                        ShowFeedback("标签必须是 1–64 个字符的单行文字");
                        return;
                    case ThreadTagChange.ThreadUnavailable:
                        ShowFeedback("此会话已不可用");
                        available = false;
                        UpdateButtons();
                        return;
                    default:
                        ShowFeedback(null);
                        await ReloadAsync();
                        if (tagged)
                            input.Text = "";
                        return;
                }
            }
            catch (DbException)
            {
                ShowFeedback("无法保存会话标签");
            }
            finally
            {
                input.IsEnabled = available;
                busy = false;
                UpdateButtons();
            }
        }

        list.SelectionChanged += (_, _) => UpdateButtons();
        input.TextChanged += (_, _) => UpdateButtons();
        add.Click += async (_, _) => await ApplyAsync(input.Text, true);
        remove.Click += async (_, _) =>
        {
            if (list.SelectedItem is string tag) await ApplyAsync(tag, false);
        };
        dialog.Opened += async (_, _) =>
        {
            input.Focus();
            await ReloadAsync();
            busy = false;
            UpdateButtons();
        };
        UpdateButtons();
        return dialog.ShowDialog(owner);
    }
}
