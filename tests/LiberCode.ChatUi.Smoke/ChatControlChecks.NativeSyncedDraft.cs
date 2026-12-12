using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    internal static void NativeSyncedDraft()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Linux isolated CLI fixture");
        const string basis = "refs/remotes/origin/main";
        var sandbox = Directory.CreateTempSubdirectory("libercode-synced-draft-");
        var root = sandbox.CreateSubdirectory("work").FullName;
        var bin = sandbox.CreateSubdirectory("bin").FullName;
        var data = Path.Combine(root, "note.txt");
        var source = Path.Combine(sandbox.FullName, "reply");
        var log = source + ".log";
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        var oldHost = Environment.GetEnvironmentVariable("GH_HOST");
        var oldReply = Environment.GetEnvironmentVariable("LIBERCODE_PR_TEST_REPLY");
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "feature");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "user.name", "Fixture");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(sandbox.FullName, "no-hooks"));
            File.WriteAllText(data, "base\n");
            Git("add", "note.txt");
            Git("commit", "-qm", "initial");
            var start = Git("rev-parse", "HEAD");
            File.WriteAllText(data, "committed\n");
            Git("commit", "-qam", "synced feature");
            var tip = Git("rev-parse", "HEAD");
            Git("remote", "add", "origin", "https://fixture.invalid/f/project.git");
            Git("update-ref", basis, start);
            Git("symbolic-ref", "refs/remotes/origin/HEAD", basis);
            Git("update-ref", "refs/remotes/origin/feature", tip);
            Git("branch", "--set-upstream-to=origin/feature");
            Git("config", "branch.feature.t3-merge-base-ref", basis);
            var refs = Git("show-ref");
            var index = Path.Combine(root, ".git", "index");
            var stage = Git("ls-files", "--stage");
            // Isolate existing worktree diff auto-refresh from the preview.
            // A rewrite of identical bytes can update index stat fields on Git 2.56.1.
            File.WriteAllText(data, "uncommitted\n");
            var original = RestoreFixtureAndRefresh(5);
            // The only available gh is this local responder. No credential, fetch, or publication.
            File.CreateSymbolicLink(Path.Combine(bin, "git"), "/usr/local/bin/git");
            var shim = Path.Combine(bin, "gh");
            File.WriteAllText(shim, """
                #!/bin/sh
                printf '%s\n' "$*" >> "$LIBERCODE_PR_TEST_REPLY.log"
                [ "$1 $2 $3 $4 $5 $6 $7 $8" = "pr list --repo fixture.invalid/f/project --head feature --state all" ] || exit 92
                IFS= read -r response < "$LIBERCODE_PR_TEST_REPLY" || exit 93
                [ "$response" != "failure" ] || exit 1
                printf '%s\n' "$response"
                """ + "\n");
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllText(source, "[]\n");
            Environment.SetEnvironmentVariable("LIBERCODE_PR_TEST_REPLY", source);
            Environment.SetEnvironmentVariable("GH_HOST", "fixture.invalid");
            Environment.SetEnvironmentVariable("PATH", bin);
            vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, root) is null, "the local feature checkout is selected");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 920, Height = 810, Content = details };
            window.Show();
            var primary = details.FindControl<Button>("DetailsCommitAndPushButton")!;
            var menu = details.FindControl<Button>("GitActionsDropdownButton")!;
            Wait(() => vm.DetailsTrackingStatusLabel.Contains("↑0 ↓0", StringComparison.Ordinal) &&
                vm.DetailsRepositoryDefaultStatusLabel.Contains("origin/main", StringComparison.Ordinal) && Calls() > 0,
                "the native view observes the synced branch, independent default delta and offline branch lookup");
            Wait(OffersDraft, "a confirmed empty PR list promotes the local draft preview on a clean synced feature");
            var lookups = Calls();
            Unchanged("committed\n", original);
            Click(window, primary);
            CheckPreview();
            Require(Calls() == lookups, "the primary preview did not query hosting again");
            Unchanged("committed\n", original);

            File.WriteAllText(data, "uncommitted\n");
            vm.RefreshThreadDetails();
            Wait(() => Calls() > lookups && !vm.DetailsCanPush && !OffersDraft(),
                "uncommitted edits retain commit review and disable push-only for the synced branch");
            Click(window, menu);
            var flyout = (Flyout)menu.Flyout!;
            Wait(() => flyout.IsOpen, "the native actions menu opens");
            var actions = ((StackPanel)flyout.Content!).Children.OfType<Button>().ToArray();
            var push = actions.Single(button => button.Name == "DetailsPushOnlyButton");
            var preview = actions.Single(button => button.Name == "DetailsPreviewPullRequestDraftButton");
            Require(!push.IsEffectivelyEnabled && preview.IsEffectivelyEnabled && preview.IsEffectivelyVisible &&
                vm.DetailsPushDisabledReason is "No local commits to push." or "没有可推送的本地提交。", "sync is not a reason to hide committed history");
            lookups = Calls();
            Unchanged("uncommitted\n", original);
            var host = TopLevel.GetTopLevel(preview)!;
            var point = preview.TranslatePoint(new Point(preview.Bounds.Width / 2, preview.Bounds.Height / 2), host)!.Value;
            host.MouseMove(point);
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            CheckPreview();
            Require(Calls() == lookups, "the dirty preview is local too");
            Unchanged("uncommitted\n", original);
            var restored = RestoreFixtureAndRefresh(10);
            foreach (var response in new[] { "failure", "not-json", "[{}]", Pr("other"), Pr("feature") })
            {
                lookups = Calls();
                File.WriteAllText(source, response + "\n");
                vm.RefreshThreadDetails();
                Wait(() => Calls() > lookups, "the ordinary branch refresh sampled the offline responder");
                if (response == Pr("feature")) Wait(() => vm.CurrentDetailsBranchPullRequest?.Number == 13, "the matching PR is known");
                Pump(350);
                Require(!OffersDraft() && vm.DetailsCanPush, "failure, malformed, filtered and open PR results never imply absence");
            }
            File.WriteAllText(source, "[]\n");
            vm.RefreshThreadDetails();
            Wait(OffersDraft, "a subsequent explicit empty result can restore the action");
            Git("remote", "set-url", "origin", "https://fixture.invalid/f/other.git");
            Unchanged("committed\n", restored);
            Click(window, primary);
            Wait(() => !OffersDraft(), "a changed fetch identity invalidates the observed shortcut on click");
            Require(!window.OwnedWindows.Any(x => x.IsVisible), "no stale preview or publication dialog opens");
            Unchanged("committed\n", restored);

            static string Pr(string branch) => $$"""
                [{"number":13,"state":"OPEN","headRefName":"{{branch}}","baseRefName":"main","headRepository":{"name":"project"},"headRepositoryOwner":{"login":"f"},"url":"https://fixture.invalid/f/project/pull/13"}]
                """;
            bool OffersDraft() => primary.IsEffectivelyEnabled && primary.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text is "Preview Pull Request Draft" or "预览拉取请求草稿");
            int Calls() => File.Exists(log) ? File.ReadAllLines(log).Length : 0;
            void CheckPreview()
            {
                Wait(() => window.OwnedWindows.Any(x => x.IsVisible && x.Name == "LocalPullRequestDraftPreview"), "opens local preview");
                var shown = window.OwnedWindows.Single(x => x.IsVisible);
                string Field(string suffix) => shown.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Single(x => x.Name == "LocalPullRequestDraft" + suffix).Text ?? "";
                Require(Field("Base") == basis + "\n" + start && Field("Head") == tip && Field("Commits") == "synced feature" &&
                    Field("Patch").Contains("+committed", StringComparison.Ordinal) &&
                    !Field("Patch").Contains("uncommitted", StringComparison.Ordinal), "only committed history enters the draft");
                var close = shown.GetVisualDescendants().OfType<Button>().Single(x => x.GetType() == typeof(Button) && x.IsEffectivelyVisible);
                Require(close.Classes.Contains("localPullRequestDraftClose"), "the dialog cannot create a PR");
                Click(shown, close);
                Wait(() => !shown.IsVisible, "the preview closes");
            }
            byte[] RestoreFixtureAndRefresh(int minutes)
            {
                File.WriteAllText(data, "committed\n");
                File.SetLastWriteTimeUtc(data, DateTime.UtcNow.AddMinutes(-minutes));
                var before = File.ReadAllBytes(index);
                Unchanged("committed\n", before);
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var rows = Task.Run(() => new GitWorkspaceService().GetWorkspaceFileDiffsAsync(root, budget.Token))
                    .GetAwaiter().GetResult();
                var after = File.ReadAllBytes(index);
                Require(rows.Count == 0, "the restored fixture is clean");
                Unchanged("committed\n", after);
                Console.WriteLine($"Ordinary worktree diff before any new PR observation: rawIndexChanged={!before.SequenceEqual(after)}; stage={stage}");
                return after;
            }
            void Unchanged(string text, byte[] expectedIndex)
            {
                Require(Git("rev-parse", "HEAD") == tip, "the observed tip is unchanged");
                Require(Git("show-ref") == refs, "the observed refs are unchanged");
                Require(Git("ls-files", "--stage") == stage, "staged modes, object IDs and paths are unchanged");
                Require(File.ReadAllText(data) == text, "the expected working text is unchanged");
                Require(File.ReadAllBytes(index).SequenceEqual(expectedIndex), "the raw index is unchanged");
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("GH_HOST", oldHost);
            Environment.SetEnvironmentVariable("LIBERCODE_PR_TEST_REPLY", oldReply);
            sandbox.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(root, "/usr/local/bin/git", args, budget.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_OPTIONAL_LOCKS"] = "0" }))
                .GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
        static void Wait(Func<bool> done, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!done() && timer.Elapsed < TimeSpan.FromSeconds(9)) Pump(20);
            Require(done(), description);
        }
    }
}
