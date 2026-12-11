using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeBranchHistory()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-native-history-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(temp.FullName, ".git", "no-hooks"));
            Git("commit", "--allow-empty", "-qm", "base excluded from review");
            var @base = Git("rev-parse", "HEAD");
            Git("commit", "--allow-empty", "-qm", "newer main-only work");
            Git("switch", "-qc", "feature/commits", @base);
            var stream = new StringBuilder();
            for (var i = 0; i < 102; i++)
            {
                var name = $"feature {i}";
                stream.Append("commit refs/heads/feature/commits\n")
                    .Append($"committer Fixture <fixture@example.invalid> {1_700_000_000 + i} +0000\n")
                    .Append($"data {name.Length}\n{name}\n");
                if (i == 0) stream.Append($"from {@base}\n");
                stream.Append('\n');
            }
            RunGit(stream.ToString(), "fast-import", "--quiet");
            Git("config", "branch.feature/commits.t3-merge-base-ref", "refs/heads/main");
            var head = Git("rev-parse", "HEAD");
            Git("notes", "add", "-m", "not a branch history subject", head);
            Git("config", "log.showNotes", "true");
            var refs = Git("show-ref");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, temp.FullName) is null, "temporary branch is active for native review");
            var panel = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 700, Height = 655, Content = panel };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => workspace.DiffCompareRef == "main" && !workspace.IsDiffLoading,
                "the real diff panel selected the configured main baseline");
            var open = panel.FindControl<Button>("OpenBranchCommitsButton")
                ?? throw new InvalidOperationException("Changes offers a native current-branch commit history action");
            Require(open.IsEffectivelyVisible && open.IsEffectivelyEnabled, "the branch commit history action can be opened");
            ClickOpen();

            var rows = panel.FindControl<ItemsControl>("BranchCommitsList")!;
            var more = panel.FindControl<TextBlock>("BranchCommitsTruncated")!;
            Wait(() => rows is { IsEffectivelyVisible: true } && rows.Items.Count == 100 &&
                more is { IsEffectivelyVisible: true }, "the visible branch history caps the 102 unique commits and reports truncation");
            Require(Property(rows.Items[0], "Sha") == head &&
                Property(rows.Items[0], "Subject") == "feature 101" &&
                Property(rows.Items[0], "CommittedAt") is ("2023-11-14T22:15:01Z" or "2023-11-14T22:15:01+00:00") &&
                Property(rows.Items[99], "Subject") == "feature 2",
                "the visible list starts at the actual tip, newest first, and ends at the hundredth unique commit");
            Require(Git("show-ref") == refs && Git("rev-parse", "HEAD") == head &&
                !File.Exists(Path.Combine(temp.FullName, ".git", "FETCH_HEAD")), "branch history reads only local history");
            Git("switch", "-qc", "other", "refs/heads/main");
            workspace.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !open.IsEffectivelyVisible && !rows.IsEffectivelyVisible && rows.Items.Count == 0 &&
                workspace.DiffCompareRef == "HEAD" && !workspace.IsDiffLoading,
                "a branch without the previous comparison clears the previous branch's commit history");

            Git("switch", "-qc", "short-history", @base);
            Git("commit", "--allow-empty", "-qm", "only short branch work");
            var shortTip = Git("rev-parse", "HEAD");
            Git("config", "branch.short-history.t3-merge-base-ref", "refs/heads/main");
            workspace.RefreshDiffFilesCommand.Execute(null);
            Wait(() => open.IsEffectivelyVisible && workspace.DiffCompareRef == "main" && !workspace.IsDiffLoading,
                "the same native action follows a different, diverged checkout");
            ClickOpen();
            Wait(() => rows.IsEffectivelyVisible && rows.Items.Count == 1 && !more.IsEffectivelyVisible,
                "the shorter forked branch excludes its merge base and newer main-only commit without reporting truncation");
            Require(Property(rows.Items[0], "Sha") == shortTip && Property(rows.Items[0], "Subject") == "only short branch work",
                "the shorter history starts at its actual pinned branch tip, not the previous branch or selected base");

            void ClickOpen()
            {
                open.BringIntoView();
                Pump(100);
                var pointer = Center(open, window);
                window.MouseMove(pointer);
                window.MouseDown(pointer, MouseButton.Left);
                window.MouseUp(pointer, MouseButton.Left);
            }

            static string? Property(object? row, string key) => row?.GetType().GetProperty(key)?.GetValue(row) as string;
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            temp.Delete(recursive: true);
        }

        string Git(params string[] args) => RunGit(null, args);
        string RunGit(string? input, params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(temp.FullName, "git", args, deadline.Token,
                input, new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> predicate, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(predicate(), reason);
        }
    }
}
