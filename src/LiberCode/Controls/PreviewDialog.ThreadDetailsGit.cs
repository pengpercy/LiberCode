using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    internal static Task<GitInitialCommitPlan?> ConfirmGitInitialCommitAsync(Window owner, GitInitialCommitPlan plan) =>
        ConfirmGitFileCommitAsync(owner, plan.Branch, plan.Message, plan.Paths, plan.Select);

    internal static Task<GitSelectedCommitPlan?> ConfirmGitSelectedCommitAsync(Window owner, GitSelectedCommitPlan plan,
        GitSelectedCommitPlan? retry) =>
        ConfirmGitFileCommitAsync<GitSelectedCommitPlan>(owner, plan.Branch, retry?.Message ?? plan.Message,
            plan.Paths, plan.Select, static selected => selected.Paths, retry?.Paths);

    private static async Task<TPlan?> ConfirmGitFileCommitAsync<TPlan>(Window owner, string branch, string initialMessage,
        IReadOnlyList<string> choices, Func<IReadOnlyList<string>, string, TPlan?> select,
        Func<TPlan, IReadOnlyList<string>>? summaryPaths = null, IReadOnlyList<string>? initialPaths = null) where TPlan : class
    {
        var first = summaryPaths is null;
        static string L(string cn, string en) => MainWindowViewModel.GitPublicationText(cn, en);
        var dialog = Create(first ? L("首次本地提交", "First Local Commit") : L("仅提交选中文件", "Commit Selected Files"),
            L("仅提交到本地", "Commit Locally"),
            out var body, out var accept, out var cancel);
        dialog.Width = 520;
        accept.IsDefault = false;
        var options = new StackPanel { Spacing = 3 };
        var files = choices.Select(path =>
            new CheckBox { Content = DisplayGitValue(path), IsChecked = first || initialPaths?.Contains(path, StringComparer.Ordinal) == true }).ToArray();
        foreach (var file in files)
        {
            file.Classes.Add(first ? "gitInitialCommitFile" : "gitSelectedCommitFile");
            options.Children.Add(file);
        }
        accept.Classes.Add(first ? "gitInitialCommitConfirm" : "gitSelectedCommitConfirm");
        var message = new TextBox { Text = initialMessage, PlaceholderText = L("提交说明", "Commit message"), MaxLength = 4000 };
        var details = new StackPanel { Spacing = 8 };
        details.Children.Add(new TextBlock { Text = L("分支：", "Branch: ") + DisplayGitValue(branch) });
        details.Children.Add(message);
        details.Children.Add(new ScrollViewer { Content = options, MaxHeight = 220 });
        details.Children.Add(new TextBlock
        {
            Text = L("只提交勾选的文件，不推送。", "Commit only the checked files. Nothing is pushed."),
            TextWrapping = TextWrapping.Wrap
        });
        body.Children.Insert(1, details);
        TPlan? selected = null;
        string[] CheckedPaths() => choices.Where((_, i) => files[i].IsChecked == true).ToArray();
        if (summaryPaths is null)
        {
            accept.Click += (_, _) =>
            {
                selected = select(CheckedPaths(), message.Text ?? "");
                if (selected is not null) dialog.Close(true);
            };
        }
        else
        {
            // Review only the bounded snapshot. Never stage or refresh Git to preview a checkbox change.
            var heading = new TextBlock { FontWeight = FontWeight.SemiBold };
            var summary = new TextBlock { Name = "SelectedCommitSummary", TextWrapping = TextWrapping.Wrap };
            var scroll = new ScrollViewer { Content = summary, MaxHeight = 88 };
            details.Children.Insert(3, heading);
            details.Children.Insert(4, scroll);
            string[] paths = [];
            string reviewedMessage = "";
            TPlan? preview = null;
            void Review(bool selectionChanged)
            {
                if (selectionChanged) paths = CheckedPaths();
                reviewedMessage = message.Text ?? "";
                var wasValid = preview is not null;
                preview = select(paths, reviewedMessage);
                accept.IsEnabled = preview is not null;
                if (!selectionChanged && wasValid == (preview is not null)) return;
                heading.Text = preview is not null ? L("本次提交的文件", "Files in this commit") :
                    paths.Length == 0 ? L("请选择要提交的文件", "Select files to commit") :
                    L("请输入有效的提交说明", "Enter a valid commit message");
                summary.Text = preview is null ? "" : string.Join("\n", summaryPaths(preview).Select(DisplayGitValue));
                scroll.IsVisible = preview is not null;
                scroll.Offset = default;
            }

            foreach (var file in files) file.IsCheckedChanged += (_, _) => Review(selectionChanged: true);
            message.PropertyChanged += (_, change) =>
            {
                if (change.Property == TextBox.TextProperty) Review(selectionChanged: false);
            };
            Review(selectionChanged: true);
            accept.Click += (_, _) =>
            {
                if (preview is null || reviewedMessage != message.Text ||
                    !paths.SequenceEqual(CheckedPaths(), StringComparer.Ordinal)) return;
                selected = preview;
                dialog.Close(true);
            };
        }
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => cancel.Focus();
        return await dialog.ShowDialog<bool>(owner) ? selected : null;
    }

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

    internal static Task<bool> ConfirmGitResumeAsync(Window owner, GitQuickPublicationReceipt receipt)
    {
        static string L(string chinese, string english) => MainWindowViewModel.GitPublicationText(chinese, english);
        return ConfirmPublicationFollowUpAsync(owner, L("确认续推", "Review Resume Push"), L("续推", "Resume Push"),
        [
            (L("工作区", "Checkout"), receipt.Checkout),
            (L("已确认提交", "Reviewed commit"), receipt.Commit),
            (L("推送目标", "Push target"), receipt.Endpoint),
            (L("远端分支", "Destination branch"), receipt.Destination)
        ], L("先核对远端，只在必要时推送已确认的提交，不会再创建提交。",
            "Check the remote first. Push only the reviewed commit if needed; do not create another commit."));
    }

    internal static Task ShowLocalPullRequestDraftAsync(Window owner, GitPullRequestDraftInputs draft)
    {
        var dialog = Create("预览拉取请求草稿", "关闭", out var body, out var close, out var cancel);
        dialog.Name = "LocalPullRequestDraftPreview";
        dialog.Width = 680;
        cancel.IsVisible = false;
        close.Classes.Add("localPullRequestDraftClose");
        close.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => close.Focus();
        var preview = new StackPanel { Spacing = 9 };
        preview.Children.Add(new TextBlock
        {
            Text = UiText.T("仅本地预览，未上传内容，也不会更改发布目标。"),
            TextWrapping = TextWrapping.Wrap
        });
        Add("LocalPullRequestDraftBase", "基准引用", draft.BaseReference + "\n" + draft.BaseCommit);
        Add("LocalPullRequestDraftHead", "当前提交", draft.HeadCommit);
        Add("LocalPullRequestDraftCommits", "提交摘要", draft.CommitSummary);
        Add("LocalPullRequestDraftFiles", "改动文件", draft.DiffSummary);
        Add("LocalPullRequestDraftTemplate", "基准分支中的 PR 模板", draft.ChangeRequestTemplate);
        Add("LocalPullRequestDraftPatch", "提交差异", draft.DiffPatch);
        body.Children.Insert(1, new ScrollViewer { Content = preview, MaxHeight = 510 });
        return dialog.ShowDialog(owner);

        void Add(string name, string label, string source)
        {
            const int displayLimit = 48_000;
            var end = Math.Min(source.Length, displayLimit);
            if (end < source.Length && char.IsHighSurrogate(source[end - 1]) && char.IsLowSurrogate(source[end])) end--;
            var shortened = end < source.Length;
            var safe = string.Join("\n", source[..end]
                .ReplaceLineEndings("\n").Split('\n').Select(DisplayGitValue));
            if (shortened) safe += "\n" + UiText.T("内容过长，预览已截断。");
            preview.Children.Add(new TextBlock { Text = UiText.T(label), FontWeight = FontWeight.SemiBold });
            preview.Children.Add(new SelectableTextBlock { Name = name, Text = safe, TextWrapping = TextWrapping.Wrap });
        }
    }

    internal static Task<bool> ConfirmGitPullRequestAsync(Window owner, GitPullRequestReview review)
    {
        static string L(string chinese, string english) => MainWindowViewModel.GitPublicationText(chinese, english);
        return ConfirmPublicationFollowUpAsync(owner, L("确认创建拉取请求", "Review Pull Request"),
            L("创建或检查拉取请求", "Create or Check Pull Request"),
        [
            (L("仓库", "GitHub repository"), "github.com/" + review.Repository),
            (L("源分支", "Head branch"), review.Head),
            (L("目标分支", "Base branch"), review.Base),
            (L("提交", "Published commit"), review.Receipt.Commit),
            (L("标题", "Title"), review.Title)
        ], L("如果已存在匹配的拉取请求，只显示结果，不重复创建。",
            "If a matching pull request already exists, show it without creating another."));
    }

    private static Task<bool> ConfirmPublicationFollowUpAsync(Window owner, string title, string label,
        IReadOnlyList<(string Label, string Value)> facts, string help)
    {
        var dialog = Create(title, label, out var body, out var accept, out var cancel);
        dialog.Width = 520;
        accept.IsDefault = false;
        var info = new StackPanel { Spacing = 4 };
        foreach (var (name, value) in facts)
            info.Children.Add(new TextBlock { Text = $"{name}: {DisplayGitValue(value)}", TextWrapping = TextWrapping.Wrap });
        info.Children.Add(new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap });
        body.Children.Insert(1, info);
        accept.Classes.Add("gitPublicationContinuationConfirm");
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowDialog<bool>(owner);
    }

    private static string DisplayGitValue(string value) => string.Concat(value.Select(character =>
        char.IsControl(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format
            ? $"\\u{(int)character:X4}" : character.ToString()));
}
