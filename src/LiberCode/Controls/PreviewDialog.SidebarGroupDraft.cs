using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    internal static Task RecoverSidebarGroupDraftsAsync(Window owner, string project, IReadOnlyList<SidebarGroupDraft> drafts)
    {
        if (drafts.Count == 0) return Task.CompletedTask;
        var dialog = Create("恢复分组草稿", "关闭", out var body, out var close, out var cancel,
            dialogName: "SidebarGroupedDraftRecovery", acceptName: "CloseSidebarGroupedDraftRecovery");
        dialog.Width = 500;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        cancel.IsVisible = false;
        var picker = new ComboBox
        {
            Name = "SidebarGroupedDraftRecoveryPicker",
            ItemsSource = Enumerable.Range(1, drafts.Count)
                .Select(index => string.Format(UiText.T("草稿 {0}"), index)).ToArray(),
            SelectedIndex = 0,
        };
        var text = new TextBox
        {
            Name = "SidebarGroupedDraftRecoveryText", Text = drafts[0].Body, IsReadOnly = true,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 180,
        };
        AutomationProperties.SetName(text, UiText.T("已保存的分组草稿"));
        var hint = new TextBlock
        {
            Text = string.Format(UiText.T("项目：{0}。这里是当前工作副本已保存的分组草稿。可复制文本，不会自动发送。"), project),
            TextWrapping = TextWrapping.Wrap,
        };
        body.Children.Insert(1, hint);
        body.Children.Insert(2, picker);
        body.Children.Insert(3, text);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0 && picker.SelectedIndex < drafts.Count)
                text.Text = drafts[picker.SelectedIndex].Body;
        };
        close.Click += (_, _) => dialog.Close();
        return dialog.ShowDialog(owner);
    }

    internal static Task StartSidebarGroupDraftAsync(Window owner, MainWindowViewModel workspace, SidebarGroupDraftStart start)
    {
        var dialog = Create("在此分组中新建会话", "发送", out var body, out var send, out var close,
            dialogName: "SidebarGroupedDraftDialog", acceptName: "SendSidebarGroupedDraft",
            cancelName: "SaveAndCloseSidebarGroupedDraft");
        dialog.Width = 500;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        send.IsDefault = false;
        close.IsCancel = false;
        close.Content = UiText.T("保存并关闭");
        var draft = start.Initial;
        var selection = workspace.SidebarGroupDraftModel(start);
        var title = new TextBlock
        {
            Name = "SidebarGroupedDraftIdentity",
            Text = start.Project.Name + " / " + start.GroupName,
            TextWrapping = TextWrapping.Wrap,
        };
        var input = new TextBox
        {
            Name = "SidebarGroupedDraftInput", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 140,
            PlaceholderText = UiText.T("输入发给该分组中新会话的第一条消息"),
            Text = draft?.Body ?? "", MaxLength = SqliteOrchestrationEngine.SidebarGroupDraftMaximumLength,
        };
        AutomationProperties.SetName(input, UiText.T("分组草稿"));
        var hint = new TextBlock
        {
            Text = selection is not null
                ? string.Format(UiText.T("当前工作副本 · 需批准 · {0}"), selection.ModelId)
                : UiText.T("没有可用模型。可以先保存纯文本草稿。"),
            TextWrapping = TextWrapping.Wrap, Classes = { "muted" },
        };
        var status = new TextBlock { Name = "SidebarGroupedDraftStatus", IsVisible = false, TextWrapping = TextWrapping.Wrap };
        var discard = new Button
        {
            Name = "DiscardUnsavedSidebarGroupedDraft", Content = UiText.T("丢弃未保存的修改并关闭"),
            IsVisible = false, Classes = { "soft" },
        };
        body.Children.Insert(1, title);
        body.Children.Insert(2, hint);
        body.Children.Insert(3, input);
        body.Children.Insert(4, status);
        body.Children.Insert(5, discard);

        var busy = false;
        var accepted = false;
        void Refresh() => send.IsEnabled = !busy && selection is not null &&
            MainWindowViewModel.IsPlainSidebarGroupDraft(input.Text ?? "");
        bool Save()
        {
            var text = input.Text ?? "";
            if (text == (draft?.Body ?? "")) return true;
            if (workspace.SaveSidebarGroupDraft(start, text, draft?.Revision, out var next))
            {
                draft = next;
                return true;
            }
            status.Text = UiText.T("分组或草稿已在别处变更。未覆盖原草稿，可复制当前文本后再关闭。");
            status.IsVisible = true;
            discard.IsVisible = true;
            return false;
        }
        input.TextChanged += (_, _) => Refresh();
        dialog.Opened += (_, _) => { Refresh(); input.Focus(); };
        dialog.Closing += (_, args) =>
        {
            if (!accepted && (busy || !Save())) args.Cancel = true;
        };
        close.Click += (_, _) => dialog.Close();
        discard.Click += (_, _) =>
        {
            if (busy) return;
            accepted = true;
            dialog.Close();
        };
        send.Click += async (_, _) =>
        {
            if (busy || selection is null || !MainWindowViewModel.IsPlainSidebarGroupDraft(input.Text ?? "") ||
                !Save() || draft is null) return;
            busy = true;
            input.IsReadOnly = true;
            close.IsEnabled = false;
            discard.IsEnabled = false;
            Refresh();
            try
            {
                if (await workspace.SendSidebarGroupDraftAsync(start, draft, selection,
                    () => dialog.IsVisible && owner.IsVisible && input.Text == draft.Body))
                {
                    accepted = true;
                    dialog.Close();
                }
                else
                {
                    status.Text = UiText.T("未能发送。草稿已保留；请重新打开分组后再试。");
                    status.IsVisible = true;
                }
            }
            finally
            {
                busy = false;
                input.IsReadOnly = false;
                close.IsEnabled = true;
                discard.IsEnabled = true;
                Refresh();
            }
        };
        return dialog.ShowDialog(owner);
    }
}
