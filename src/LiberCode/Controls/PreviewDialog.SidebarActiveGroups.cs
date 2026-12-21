using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    public static Task EditSidebarActiveGroupAsync(Window owner, Func<string, bool> saveName) =>
        EditSidebarActiveGroupNameAsync(owner, null, saveName);

    public static Task RenameSidebarActiveGroupAsync(Window owner, string currentName, Func<string, bool> saveName) =>
        EditSidebarActiveGroupNameAsync(owner, currentName, saveName);

    public static Task ConfirmDissolveSidebarGroupAsync(Window owner, string name, int count, Func<bool> apply)
    {
        var dialog = Create("解散会话分组？", "解散分组", out var body, out var confirm, out var cancel,
            dialogName: "SidebarDissolveActiveGroupDialog", acceptName: "ConfirmSidebarDissolveActiveGroup",
            cancelName: "CancelSidebarDissolveActiveGroup");
        confirm.IsDefault = false;
        var explanation = new TextBlock
        {
            Text = string.Format(UiText.T("从分组「{0}」中移出 {1} 条会话，保留会话、项目归属和历史记录。"), name, count),
            TextWrapping = TextWrapping.Wrap,
        };
        var status = new TextBlock
        {
            Text = UiText.T("会话分组已变化或不可用，请重新打开分组菜单后再试。"),
            IsVisible = false, TextWrapping = TextWrapping.Wrap, Classes = { "muted" },
        };
        body.Children.Insert(1, explanation);
        body.Children.Insert(2, status);
        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += (_, _) =>
        {
            if (apply()) dialog.Close();
            else { status.IsVisible = true; confirm.IsEnabled = false; }
        };
        return dialog.ShowDialog(owner);
    }

    private static Task EditSidebarActiveGroupNameAsync(Window owner, string? currentName, Func<string, bool> saveName)
    {
        var renaming = currentName is not null;
        var dialog = Create(renaming ? "重命名会话分组…" : "加入会话分组…", "保存", out var body, out var save, out var cancel,
            dialogName: renaming ? "SidebarRenameActiveGroupEditor" : "SidebarActiveGroupEditor",
            acceptName: renaming ? "ConfirmSidebarRenameActiveGroup" : "ConfirmSidebarActiveGroup");
        save.IsEnabled = renaming;
        var input = new TextBox
        {
            Name = renaming ? "SidebarRenameActiveGroupName" : "SidebarActiveGroupName", MaxLength = 80,
            Text = currentName ?? "",
            PlaceholderText = UiText.T(renaming ? "输入新的会话分组名称" : "输入新名称，或输入现有分组的名称"),
        };
        AutomationProperties.SetName(input, UiText.T("会话分组名称"));
        var status = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        body.Children.Insert(1, input);
        body.Children.Insert(2, status);
        input.TextChanged += (_, _) =>
        {
            status.IsVisible = false;
            save.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        };
        dialog.Opened += (_, _) =>
        {
            input.Focus();
            if (renaming) input.SelectAll();
        };
        cancel.Click += (_, _) => dialog.Close();
        save.Click += (_, _) =>
        {
            if (input.Text is not { } name || string.IsNullOrWhiteSpace(name)) return;
            if (saveName(name)) dialog.Close();
            else
            {
                status.Text = UiText.T("无法保存会话分组，请重新打开会话菜单后再试。");
                status.IsVisible = true;
            }
        };
        return dialog.ShowDialog(owner);
    }
}
