using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ConfiguredChangesBase()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-configured-diff-fixture-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const string featureBranch = "feature/configured-base";
        var config = $"branch.{featureBranch}.gh-merge-base";
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(temp.FullName, ".git", "no-hooks"));
            Git("commit", "--allow-empty", "-qm", "seed");
            var original = Git("rev-parse", "HEAD");
            Git("remote", "add", "origin", "https://example.invalid/fixture/origin.git");
            Git("remote", "add", "upstream", "https://example.invalid/fixture/upstream.git");
            // A slash forms part of the actual remote name, not an extra ref boundary.
            Git("config", "remote.canonical/team.url", "https://example.invalid/fixture/team.git");
            Git("update-ref", "refs/remotes/origin/main", original);
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            File.WriteAllText(Path.Combine(temp.FullName, "upstream.txt"), "unrelated upstream work\n");
            Git("add", "upstream.txt");
            Git("commit", "-qm", "upstream work");
            var upstream = Git("rev-parse", "HEAD");
            Git("update-ref", "refs/remotes/upstream/main", upstream);
            Git("update-ref", "refs/remotes/canonical/team/main", upstream);
            Git("branch", "release/v2");
            Git("switch", "-qc", featureBranch);
            File.WriteAllText(Path.Combine(temp.FullName, "feature.txt"), "feature work\n");
            Git("add", "feature.txt");
            Git("commit", "-qm", "feature work");
            var tip = Git("rev-parse", "HEAD");
            Git("config", config, "upstream/main");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, temp.FullName) is null, "the temporary repository supplies native Changes");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 700, Height = 650, Content = panel };
            window.Show();
            var rowsRequest = typeof(MainWindowViewModel).GetField("_diffRowsRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var initialRequest = (int)rowsRequest.GetValue(vm)!;
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => (int)rowsRequest.GetValue(vm)! != initialRequest && !vm.IsDiffLoading,
                "the workspace publishes its first native comparison");
            Require(vm.DiffCompareRef == "upstream/main" &&
                vm.InspectorDiffFiles.Select(row => row.RelativePath).SequenceEqual(["feature.txt"]),
                $"native Changes uses the configured exact branch base, not HEAD or unrelated upstream work (observed {vm.DiffCompareRef}: {string.Join(", ", vm.InspectorDiffFiles.Select(row => row.RelativePath))})");
            Ahead(1);

            var exactConfig = $"branch.{featureBranch}.t3-merge-base-ref";
            Git("config", exactConfig, "refs/remotes/upstream/missing");
            Recheck("canonical/team/main", "canonical/team/main", 1);
            Require(vm.InspectorDiffFiles.Select(row => row.RelativePath).SequenceEqual(["feature.txt"]),
                "a stale full-ref setting still honors the valid legacy branch base and its real diff rows");
            Git("config", exactConfig, "origin/main");
            Recheck("upstream/main", "upstream/main", 1);
            Git("config", "--unset", exactConfig);
            Recheck("release/v2", "release/v2", 1);
            foreach (var value in new[] { "origin/main", "upstream/missing", "main" })
            {
                Recheck(value, "origin/main", 2);
                Require(vm.DiffTotalAddedLabel == "+2" && vm.DiffTotalRemovedLabel == "-0",
                    "the real origin baseline reports both branch commits");
            }

            File.WriteAllText(Path.Combine(temp.FullName, "upstream.txt"), "feature edits upstream file\n");
            foreach (var shadowRef in new[] { "refs/heads/upstream/main", "refs/tags/upstream/main" })
            {
                Git("update-ref", shadowRef, original);
                Recheck("refs/remotes/upstream/main", "refs/remotes/upstream/main", 1);
                Require(vm.InspectorDiffFiles.Select(row => row.RelativePath).Order(StringComparer.Ordinal).SequenceEqual(["feature.txt", "upstream.txt"]) &&
                    vm.DiffTotalAddedLabel == "+2" && vm.DiffTotalRemovedLabel == "-1",
                    $"the full configured ref wins over {shadowRef} and preserves dirty changes");
                var feature = vm.InspectorDiffFiles.Single(row => row.RelativePath == "feature.txt");
                var upstreamRow = vm.InspectorDiffFiles.Single(row => row.RelativePath == "upstream.txt");
                Require(feature is { Status: "A", AddedLines: 1, RemovedLines: 0 } &&
                    upstreamRow is { Status: "M", AddedLines: 1, RemovedLines: 1 },
                    "the selected range reports both the committed addition and the dirty edit");
                if (!upstreamRow.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(upstreamRow);
                Pump(110);
                var action = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == "OpenDiffVersionsButton" && ReferenceEquals(button.DataContext, upstreamRow) &&
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                action.BringIntoView();
                Pump(120);
                var pointer = Center(action, window);
                window.MouseMove(pointer);
                window.MouseDown(pointer, MouseButton.Left);
                window.MouseUp(pointer, MouseButton.Left);
                Wait(() => ReadVersion("DiffOldVersionText", upstreamRow) == "unrelated upstream work\n" &&
                    ReadVersion("DiffNewVersionText", upstreamRow) == "feature edits upstream file\n",
                    $"the visible old and new versions come from the pinned remote comparison and dirty disk despite {shadowRef}");
                vm.ToggleDiffFileExpandedCommand.Execute(upstreamRow);
                Git("update-ref", "-d", shadowRef);
            }
            var before = Git("show-ref");
            var indexPath = Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var index = File.ReadAllBytes(indexPath);
            var trigger = panel.FindControl<Button>("DiffCompareTargetButton")!;
            trigger.Flyout!.ShowAt(trigger);
            var flyout = (StackPanel)((Flyout)trigger.Flyout).Content!;
            var search = flyout.Children.OfType<TextBox>().Single();
            var choices = (ItemsControl)flyout.Children.OfType<ScrollViewer>().Single().Content!;
            Wait(() => choices.Items.Count >= 4, "the actual native comparison picker has loaded");
            search.Text = "HEAD";
            Wait(() => choices.Items.Count == 1, "the asynchronous picker exposes exactly one matching HEAD choice");
            search.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Wait(() => vm.DiffCompareRef == "HEAD" && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles[0].RelativePath == "upstream.txt", "an explicit native HEAD pick overrides configured comparison");
            Require(Git("show-ref") == before && Git("rev-parse", "HEAD") == tip &&
                File.ReadAllBytes(indexPath).SequenceEqual(index) && !File.Exists(Path.Combine(temp.FullName, ".git", "FETCH_HEAD")),
                "reading comparisons changes neither refs, index, nor network state");

            string? ReadVersion(string name, DiffFileGroupViewModel row) => panel.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(text => text.Name == name && ReferenceEquals(text.DataContext, row) && text.IsEffectivelyVisible)?.Text;

            void Recheck(string value, string label, int count)
            {
                var request = typeof(MainWindowViewModel).GetField("_diffRowsRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var beforeRequest = (int)request.GetValue(vm)!;
                Git("config", config, value);
                vm.RefreshDiffFilesCommand.Execute(null);
                Wait(() => (int)request.GetValue(vm)! != beforeRequest && vm.DiffCompareRef == label && !vm.IsDiffLoading,
                    "the refreshed Changes result follows the configured ref");
                Ahead(count);
            }

            void Ahead(int count)
            {
                var pending = new GitWorkspaceService().GetNoUpstreamDefaultDeltaAsync(temp.FullName, featureBranch, deadline.Token);
                Wait(() => pending.IsCompletedSuccessfully, "the no-upstream tracking observation settled");
                Require(pending.Result is { } delta && delta.AheadCount == count,
                    "the shipping count uses the same true configured base as Changes");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            temp.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(temp.FullName, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = "",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> condition, string description)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(8)) Pump(15);
            Require(condition(), description);
        }
    }
}
