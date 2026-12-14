using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen GitVcsDriverCore.test.ts:5052. Keep both tracking refs entirely local.
    internal static void NativeRecordedBranchChanges()
    {
        const string branch = "feature/from-local-main";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-recorded-branch-");
        var repo = fixture.CreateSubdirectory("repo").FullName;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, "no-hooks"));
            Git("config", "branch.autoSetupMerge", "false");
            Git("commit", "--allow-empty", "-qm", "seed");
            foreach (var remote in new[] { "origin", "upstream" })
                Git("remote", "add", remote, Path.Combine(fixture.FullName, remote));
            Git("update-ref", "refs/remotes/origin/main", "HEAD");
            File.WriteAllText(Path.Combine(repo, "upstream.txt"), "unrelated upstream work\n");
            Git("add", "--", "upstream.txt");
            Git("commit", "-qm", "upstream work");
            Git("update-ref", "refs/remotes/upstream/main", "HEAD");
            Git("branch", "--set-upstream-to=upstream/main", "main");
            Git("switch", "-qc", branch);
            Git("config", $"branch.{branch}.t3-merge-base", "main");
            File.WriteAllText(Path.Combine(repo, "feature.txt"), "intended branch change\n");
            Git("add", "--", "feature.txt");
            Git("commit", "-qm", "feature work");
            var refs = Git("show-ref", "--head");
            var index = Path.Combine(repo, ".git", "index");
            var bytes = File.ReadAllBytes(index);

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, repo) is null, "the temporary repository supplies native branch details");
            var details = new ThreadDetails { DataContext = vm };
            var panel = new RightPanelTabs { DataContext = vm };
            Grid.SetColumn(panel, 1);
            var owner = window = new Window { Width = 1160, Height = 760,
                Content = new Grid { ColumnDefinitions = new ColumnDefinitions("410,*"), Children = { details, panel } } };
            owner.Show();
            owner.Activate();
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var tracking = details.FindControl<TextBlock>("ThreadDetailsTrackingStatus")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == branch && Ahead("upstream/main", 1),
                "the local ahead count uses main's actual tracking branch");
            var changes = details.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter is "Diff");
            OpenPicker();
            Require(WaitForStats("upstream/main", 1),
                "the branch picker must show committed +1 -0 against upstream/main, separately from the clean worktree");
            Require(Ahead("upstream/main", 1) && Shows(changes, "+0") && Shows(changes, "-0"),
                "the committed count neither invents an upstream nor changes worktree totals");
            ClosePicker();
            Press(changes);
            Wait(() => vm.IsRightPanelOpen && vm.IsDiffTab && !vm.IsDiffLoading && vm.DiffCompareRef == "upstream/main" &&
                Shows(panel.FindControl<Button>("DiffCompareTargetButton")!, "upstream/main") &&
                vm.InspectorDiffFiles.Count == 1 && vm.InspectorDiffFiles[0].RelativePath == "feature.txt" &&
                Shows(panel, "feature.txt") && vm.DiffTotalAddedLabel == "+1" && vm.DiffTotalRemovedLabel == "-0",
                "the visible Changes preview contains only the intended feature file at the same recorded base");

            // Changing only the local branch's tracking configuration must invalidate the previous result.
            Git("branch", "--set-upstream-to=origin/main", "main");
            OpenPicker();
            Require(!Stats("upstream/main", 1) && WaitForStats("origin/main", 2) && Ahead("origin/main", 2),
                "reopening after retargeting main shows both commits, never the previous +1");
            ClosePicker();
            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(b =>
                ReferenceEquals(b.Command, vm.RefreshDiffFilesCommand) && b.IsEffectivelyVisible);
            Press(refresh);
            Wait(() => !vm.IsDiffLoading && vm.DiffCompareRef == "origin/main" && vm.InspectorDiffFiles.Count == 2 &&
                Shows(panel, "upstream.txt") && Shows(panel, "feature.txt") && vm.DiffTotalAddedLabel == "+2",
                "refreshing Changes follows the retargeted comparison, not a cached upstream");

            Git("branch", "--set-upstream-to=upstream/main", "main");
            OpenPicker();
            ClosePicker();
            OpenPicker();
            Require(!Stats("origin/main", 2) && WaitForStats("upstream/main", 1) && Ahead("upstream/main", 1),
                "dropping an earlier visit cannot restore the wrong base or totals");
            ClosePicker();
            Require(refs == Git("show-ref", "--head") && Git("branch", "--show-current") == branch &&
                bytes.SequenceEqual(File.ReadAllBytes(index)) && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "reading the recorded comparison leaves the real index and all local refs alone");

            bool Ahead(string basis, int n) => tracking.IsEffectivelyVisible && tracking.Bounds.Width > 0 &&
                (tracking.Text == $"No upstream · {n} ahead of {basis}" || tracking.Text == $"未配置上游，比 {basis} 多 {n} 个提交");
            bool Stats(string basis, int n) => content.Children.OfType<TextBlock>().Any(label =>
                label.Name == "RecordedBranchTotals" && label.IsEffectivelyVisible && label.Bounds.Height > 0 &&
                (label.Text == $"Committed vs {basis} · +{n} -0" || label.Text == $"已提交 · 对比 {basis} · +{n} -0"));
            bool WaitForStats(string basis, int n)
            {
                var clock = Stopwatch.StartNew();
                while (!Stats(basis, n) && clock.Elapsed < TimeSpan.FromSeconds(6)) Pump(20);
                return Stats(basis, n);
            }
            void OpenPicker()
            {
                Press(picker);
                Wait(() => flyout.IsOpen && content.IsEffectivelyVisible, "the real branch menu opens");
            }
            void ClosePicker()
            {
                flyout.Hide();
                Wait(() => !flyout.IsOpen, "the branch menu is closed");
                Pump(60);
            }
            void Press(Button button)
            {
                Wait(() => button.IsEffectivelyEnabled && button.IsEffectivelyVisible && button.Bounds.Width > 0 &&
                    owner.InputHitTest(Center(button, owner)) is Visual hit && (hit == button || button.IsVisualAncestorOf(hit)),
                    "the native action owns the pointer target");
                Click(owner, button);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = "",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
        static bool Shows(Control root, string text) => root.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text == text && t.Bounds.Width > 0);
        static void Wait(Func<bool> ready, string reason)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(ready(), reason);
        }
    }
}
