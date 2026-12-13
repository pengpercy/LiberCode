using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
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

    internal static void NativeRemoteOnlyWorktreeChangesBase()
    {
        foreach (var requested in new[] { "release/v2", "origin/release/v2" }) Verify(requested);

        Verify("release/v2", lockFirstWrite: true);

        static void Verify(string requested, bool lockFirstWrite = false)
        {
            const string leaf = "release/v2", branch = "feature/native-review", fixtureFile = "same.txt";
            const string main = "main version\n", release = "release v2 baseline\n";
            const string feature = "committed feature version\n", dirty = "dirty feature version\n";
            var temp = Directory.CreateTempSubdirectory("libercode-remote-only-review-");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            try
            {
                var repo = temp.CreateSubdirectory("source").FullName;
                var storage = temp.CreateSubdirectory("managed").FullName;
                Git(repo, "init", "-qb", "main");
                Git(repo, "config", "user.name", "Fixture");
                Git(repo, "config", "user.email", "fixture@example.invalid");
                Git(repo, "config", "commit.gpgsign", "false");
                Git(repo, "config", "core.autocrlf", "false");
                Git(repo, "config", "core.hooksPath", Path.Combine(temp.FullName, "no-hooks"));
                Git(repo, "remote", "add", "origin", Path.Combine(temp.FullName, "nonexistent-origin.git"));
                Commit(repo, main, "main fixture");
                var mainOid = Git(repo, "rev-parse", "HEAD");
                Git(repo, "update-ref", "refs/remotes/origin/main", mainOid);
                Git(repo, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
                Git(repo, "switch", "--detach", "HEAD");
                Commit(repo, release, "release fixture");
                var releaseOid = Git(repo, "rev-parse", "HEAD");
                Git(repo, "update-ref", "refs/remotes/origin/" + leaf, releaseOid);
                Git(repo, "switch", "main");
                Require(Git(repo, "branch", "--list", leaf) == "", "release/v2 really is remote-only in this checkout");
                string checkout;
                if (lockFirstWrite)
                {
                    // GitVcsDriverCore.test.ts:7729. Exercise the native, fixed
                    // branch settings writer after creating a real linked checkout.
                    checkout = Path.Combine(storage, "review");
                    Git(repo, "worktree", "add", "-q", "-b", branch, checkout, releaseOid);
                    const string key = "branch." + branch + ".t3-merge-base";
                    var config = Path.Combine(repo, ".git", "config");
                    var original = File.ReadAllBytes(config);
                    var path = config + ".lock";
                    const string foreign = "other writer";
                    File.WriteAllText(path, foreign);
                    var failures = 0;
                    Task.Run(() => new GitWorkspaceService().RememberRemoteOnlyWorktreeBaseAsync(
                        repo, checkout, branch, requested, releaseOid, deadline.Token, candidate =>
                        {
                            // Called only after a real exclusive create has failed.
                            var attributes = File.GetAttributes(candidate);
                            Require(++failures == 1 && File.ReadAllText(candidate) == foreign &&
                                File.ReadAllBytes(config).SequenceEqual(original), "foreign lock and config remain intact");
                            File.Delete(path); // the fixture releases only its own lock
                            return attributes;
                        })).GetAwaiter().GetResult();
                    Require(failures == 1 && !File.Exists(path) &&
                        Git(repo, "config", "--local", "--get-all", key) == leaf &&
                        Git(checkout, "config", "--local", "--get-all", key + "-ref") == "refs/remotes/origin/" + leaf,
                        "one failed lock attempt is followed by the exact, single-valued comparison settings");
                }
                else
                {
                    var manager = new ManagedProjectWorktrees(storage);
                    var worktree = Task.Run(() => manager.CreateAsync(repo, new ProjectConfiguration(), null,
                        branch, requested, deadline.Token)).GetAwaiter().GetResult();
                    checkout = worktree.ProjectPath;
                }
                Require(Git(checkout, "rev-parse", "HEAD") == releaseOid &&
                    File.ReadAllText(Path.Combine(checkout, fixtureFile)) == release,
                    "the actual worktree starts at the remote-only release commit");
                Commit(checkout, feature, "feature fixture");
                var featureOid = Git(checkout, "rev-parse", "HEAD");
                File.WriteAllText(Path.Combine(checkout, fixtureFile), dirty);
                var before = Git(checkout, "show-ref");
                var indexPath = Git(checkout, "rev-parse", "--path-format=absolute", "--git-path", "index");
                var index = File.ReadAllBytes(indexPath);
                var database = Path.Combine(temp.FullName, "workspace.sqlite");
                using (var writer = new SqliteOrchestrationEngine(database))
                {
                    writer.WriteSetting("providers.enableUpdateChecks", "false");
                    writer.WriteSetting("project.location:remote-only-review", checkout);
                    writer.CreateThread("remote-only-review", "Fixture", "Reopen review", Selection);
                }
                using var reopened = new SqliteOrchestrationEngine(database);
                var workspace = new MainWindowViewModel(reopened);
                var panel = new RightPanelTabs { DataContext = workspace };
                var window = new Window { Width = 740, Height = 790, Content = panel };
                try
                {
                    window.Show(); Pump(110);
                    Require(workspace.ActiveThread?.ProjectId == "remote-only-review" &&
                        workspace.Projects.Single(project => project.Id == "remote-only-review").Location == checkout,
                        "a newly created local conversation owns the real checkout without managed history");
                    workspace.SelectInspectorTabCommand.Execute("Diff");
                    Wait(() => !workspace.IsDiffLoading && workspace.InspectorDiffFiles.Any(row => row.RelativePath == fixtureFile),
                        "native Changes displays the real modified file");
                    var file = workspace.InspectorDiffFiles.Single(row => row.RelativePath == fixtureFile);
                    if (!file.IsExpanded) workspace.ToggleDiffFileExpandedCommand.Execute(file);
                    Wait(() => VersionButton() is not null, "the actual Versions control is available on this change");
                    var open = VersionButton()!;
                    open.BringIntoView(); Pump(70); Click(window, open);
                    Wait(() => ReadVersion("DiffOldVersionText") is { Length: > 0 } && ReadVersion("DiffNewVersionText") is { Length: > 0 },
                        "both real Git/disk file versions are loaded and visible");
                    Require(ReadVersion("DiffOldVersionText") == release && ReadVersion("DiffNewVersionText") == dirty,
                        $"reopened native Changes uses release old text, not HEAD or main ({requested}, actual {workspace.DiffCompareRef}: {ReadVersion("DiffOldVersionText")})");
                    Require(Git(repo, "config", "--get", $"branch.{branch}.t3-merge-base") == leaf &&
                        Git(checkout, "rev-parse", "HEAD") == featureOid && Git(checkout, "show-ref") == before &&
                        File.ReadAllBytes(indexPath).SequenceEqual(index) && Git(repo, "rev-parse", "HEAD") == mainOid &&
                        !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")) && !Directory.Exists(Path.Combine(temp.FullName, "nonexistent-origin.git")),
                        "review uses the stored normalized leaf and never fetches or modifies refs, index, or the original checkout");

                    Button? VersionButton() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.Name == "OpenDiffVersionsButton" && ReferenceEquals(button.DataContext, file) &&
                        button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                    string? ReadVersion(string name) => panel.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box =>
                        box.Name == name && ReferenceEquals(box.DataContext, file) && box.IsEffectivelyVisible)?.Text;
                }
                finally
                {
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(workspace, null);
                }
            }
            finally { temp.Delete(recursive: true); }

            void Commit(string directory, string text, string title)
            {
                File.WriteAllText(Path.Combine(directory, fixtureFile), text);
                Git(directory, "add", "--", fixtureFile);
                Git(directory, "commit", "-qm", title);
            }

            string Git(string directory, params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "git", args, deadline.Token,
                    environment: new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = "",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, result.StdErr);
                return result.StdOut.TrimEnd('\r', '\n');
            }
        }

        static void Wait(Func<bool> condition, string description)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(8)) Pump(15);
            Require(condition(), description);
        }
    }
}
