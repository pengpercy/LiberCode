using System.Data.Common;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    public static Task EditThreadGoalAsync(Window owner, Func<ThreadGoalSnapshot?> read,
        Func<string?, string?, ThreadGoalChange> set)
    {
        var dialog = Create("会话目标…", "保存", out var body, out var save, out var cancel);
        // Enter in the goal editor inserts a line break and never saves implicitly.
        save.IsDefault = false;
        cancel.Click += (_, _) => dialog.Close();

        var explanation = new TextBlock
        {
            Text = UiText.T("目标仅保存在本机，不会发送或自动执行。"),
            TextWrapping = TextWrapping.Wrap,
            Classes = { "muted" },
        };
        var input = new TextBox
        {
            AcceptsReturn = true, MinHeight = 100, MaxHeight = 230, TextWrapping = TextWrapping.Wrap,
            PlaceholderText = UiText.T("写下这个会话的目标"),
        };
        AutomationProperties.SetName(input, UiText.T("会话目标"));
        var clear = new Button { Content = UiText.T("清除已保存的目标"), Classes = { "soft" } };
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        body.Children.Insert(1, explanation);
        body.Children.Insert(2, input);
        body.Children.Insert(3, clear);
        body.Children.Insert(4, feedback);

        var busy = true;
        var blocked = false;
        ThreadGoalSnapshot? snapshot = null;
        void UpdateButtons()
        {
            var ready = !busy && !blocked && snapshot is not null;
            // Leave local edits selectable and copyable after a conflict.
            input.IsReadOnly = !ready;
            save.IsEnabled = ready && !string.IsNullOrWhiteSpace(input.Text);
            clear.IsEnabled = ready && snapshot!.Objective is not null;
        }

        void ShowFeedback(string text)
        {
            feedback.Text = UiText.T(text);
            feedback.IsVisible = true;
        }

        async Task ApplyAsync(string? text)
        {
            if (busy || blocked || snapshot is not { } loaded)
                return;
            busy = true;
            UpdateButtons();
            try
            {
                switch (await Task.Run(() => set(loaded.Revision, text)))
                {
                    case ThreadGoalChange.Applied:
                    case ThreadGoalChange.Unchanged:
                        dialog.Close();
                        return;
                    case ThreadGoalChange.InvalidObjective:
                        ShowFeedback("目标必须包含文字且不超过 4096 个字符。");
                        break;
                    case ThreadGoalChange.Conflict:
                        blocked = true;
                        ShowFeedback("目标已在另一个窗口更新。请重新打开后再编辑。");
                        break;
                    case ThreadGoalChange.ThreadUnavailable:
                        blocked = true;
                        ShowFeedback("此会话已不可用");
                        break;
                }
            }
            catch (DbException)
            {
                ShowFeedback("无法保存会话目标，请重试。");
            }
            finally
            {
                busy = false;
                UpdateButtons();
            }
        }

        dialog.Opened += async (_, _) =>
        {
            try
            {
                snapshot = await Task.Run(read);
                if (snapshot is null)
                    ShowFeedback("此会话已不可用");
                else
                    input.Text = snapshot.Objective ?? "";
            }
            catch (DbException)
            {
                ShowFeedback("无法读取会话目标");
            }
            finally
            {
                busy = false;
                UpdateButtons();
                if (snapshot is not null)
                    input.Focus();
            }
        };
        input.TextChanged += (_, _) => UpdateButtons();
        save.Click += async (_, _) => await ApplyAsync(input.Text);
        clear.Click += async (_, _) => await ApplyAsync(null);
        UpdateButtons();
        return dialog.ShowDialog(owner);
    }
}
