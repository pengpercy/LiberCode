using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    internal static Task<bool> ConfirmGitPublicationAsync(Window owner, GitQuickPublicationPlan plan)
    {
        static string L(string chinese, string english) => MainWindowViewModel.GitPublicationText(chinese, english);
        var staged = plan.Staged;
        var dialog = Create(staged is null ? L("确认推送", "Review push") : L("确认提交并推送", "Review commit and push"),
            staged is null ? L("推送", "Push") : L("提交并推送", "Commit & Push"),
            out var body, out var accept, out var cancel);
        dialog.Width = 520;
        accept.IsDefault = false;

        var info = new StackPanel { Spacing = 4 };
        void Add(string label, string value) => info.Children.Add(new TextBlock
        {
            Text = $"{label}: {DisplayGitValue(value)}",
            TextWrapping = TextWrapping.Wrap
        });
        Add(L("工作区", "Checkout"), plan.Checkout);
        Add(L("分支", "Local branch"), plan.Branch);
        Add(L("当前提交", "Current commit"), plan.CurrentCommit);
        Add(L("推送目标", "Push target"), $"{plan.Remote} · {plan.Endpoint}");
        Add(L("远端分支", "Destination branch"), plan.RemoteBranch);
        if (staged is not null)
        {
            Add(L("提交说明", "Commit message"), staged.Message);
            info.Children.Add(new TextBlock
            {
                Text = L("只提交以下已暂存的文件。未暂存的改动不会加入提交。",
                    "Only the staged files below will be committed. Unstaged changes are not included."),
                TextWrapping = TextWrapping.Wrap
            });
            info.Children.Add(new ListBox
            {
                Name = "GitPublicationStagedFiles",
                MaxHeight = 200,
                ItemsSource = staged.StagedFiles.Select(file => $"{file.Status}  {DisplayGitValue(file.RelativePath)}").ToArray(),
                ItemTemplate = new FuncDataTemplate<string>((item, _) => new TextBlock
                {
                    Text = item, TextWrapping = TextWrapping.Wrap
                })
            });
        }
        info.Children.Add(new TextBlock
        {
            Text = L("推送可能包含目标分支尚未收到的本地历史提交。",
                "The push may also include earlier local commits not yet on the destination branch."),
            TextWrapping = TextWrapping.Wrap
        });
        body.Children.Insert(1, info);
        accept.Classes.Add("gitPublicationConfirm");
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowDialog<bool>(owner);
    }

    private static string DisplayGitValue(string value) => string.Concat(value.Select(character =>
        char.IsControl(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format
            ? $"\\u{(int)character:X4}" : character.ToString()));
}
