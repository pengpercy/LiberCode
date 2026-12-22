using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDefaultCleanAheadPrimary()
    {
        // Frozen packages/client-runtime/src/state/gitActions.test.ts:32–46,
        // only the tracked default branch vector. Never accept a review or
        // infer a destination for a branch without an upstream.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var sandbox = Directory.CreateTempSubdirectory("lc-default-clean-ahead-primary-");
        var checkout = sandbox.CreateSubdirectory("work").FullName;
        var endpoint = sandbox.CreateSubdirectory("offline-target").FullName;
        var other = sandbox.CreateSubdirectory("other-offline-target").FullName;
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "core.hooksPath", Path.Combine(sandbox.FullName, "no-hooks"));
            // Construct a fixed, disposable commit graph directly; no git
            // commit, push, fetch, remote server or hosting client is needed.
            var tree = Seed("tree", "");
            const string who = "Fixture <fixture@example.invalid> 1700000000 +0000";
            var remoteTip = Seed("commit", $"tree {tree}\nauthor {who}\ncommitter {who}\n\nbase\n");
            var tip = Seed("commit", $"tree {tree}\nparent {remoteTip}\nauthor {who}\ncommitter {who}\n\nahead\n");
            Git("update-ref", "refs/heads/main", tip);
            Git("remote", "add", "origin", endpoint);
            Git("update-ref", "refs/remotes/origin/main", remoteTip);
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            Git("branch", "--set-upstream-to=origin/main");
            Require(Git("status", "--porcelain=v1") == "" && Git("rev-list", "--count", "@{upstream}..HEAD") == "1" &&
                Git("rev-list", "--count", "HEAD..@{upstream}") == "0" && Git("symbolic-ref", "refs/remotes/origin/HEAD") ==
                "refs/remotes/origin/main" && Git("remote", "get-url", "--push", "--all", "origin") == endpoint,
                "the fixture has one clean existing commit ahead of its exact tracked default and local push endpoint");
            var observed = Observe();
            Require(observed is { Branch: "main", Remote: "origin", DefaultBranch: "main", HasUpstream: true,
                    DefaultRef: "refs/remotes/origin/main", UpstreamRef: "refs/remotes/origin/main", AheadOfDefault: 1,
                    Tracking: { Ahead: 1, Behind: 0 } } && observed.Tip == tip &&
                observed.DefaultTip == remoteTip && observed.OwnRemoteTip == remoteTip,
                "the real local shipping receipt binds the cached default, its upstream and exact ahead tip");
            var stage = Git("ls-files", "--stage");
            var refs = Git("show-ref");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            // Even accidental PR enrichment cannot start a hosting client.
            // Actual Git details/publication still read the disposable repository.
            var inert = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                if (directory == checkout && exe == "git" && args.Count > 0 && args[0] == "remote")
                    return Task.FromResult((0, $"origin {endpoint} (fetch)\norigin {endpoint} (push)", ""));
                return Task.FromResult((1, "", "Inert local publication fixture."));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(inert));
            Require(AddLocalProjectFixture(vm, checkout) is null, "the disposable local checkout is selected");
            var details = new ThreadDetails { DataContext = vm };
            owner = new Window { Width = 790, Height = 790, Content = details };
            owner.Show();
            var primary = details.FindControl<Button>("DetailsCommitAndPushButton")!;
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" &&
                vm.DetailsTrackingStatusLabel.Contains("↑1", StringComparison.Ordinal) && vm.CurrentDetailsBranchPullRequest is null,
                "the real Git details load the clean tracked default and one ahead commit");
            primary.BringIntoView();
            Wait(() => primary.IsEffectivelyVisible && vm.DetailsPublicationReady && vm.DetailsCanPush &&
                primary.IsEffectivelyEnabled, "actual primary action and explicit publication review are available");
            Unchanged(refs);
            Console.WriteLine("native clean default ahead preflight: actual details show a clean tracked default one commit ahead with exact local endpoint");

            if (Labels(primary).Any(text => text is "Commit & Push" or "提交并推送"))
            {
                // Old primary chooses a new-commit path, which is safely
                // rejected with no staged files. Even unexpected review is cancelled.
                vm.DetailsGitFeedback = "";
                Press(primary);
                Wait(() => vm.DetailsGitFeedback.Length > 0 || VisibleReview() is not null,
                    "old primary resolves its real read-only preparation");
                if (VisibleReview() is { } unexpected) Cancel(unexpected);
                Require(vm.DetailsGitFeedback is
                    "没有已暂存的改动。请先暂存要提交的文件，未暂存的文件不会自动加入。" or
                    "No staged changes. Stage the files you want to commit; unstaged files are not added automatically.",
                    "the old primary refuses the clean checkout for missing staged changes");
                Unchanged(refs);
                Console.WriteLine("native clean default ahead old outcome: physical Commit & Push rejected existing clean history as no staged changes");
            }
            Require(primary.IsEffectivelyEnabled && OffersPush(),
                "native clean default ahead red: the actual clean tracked default primary must offer Push for existing commits");

            // Only click the already verified Push affordance. It must open a
            // distinct explicit local review; the test never presses accept.
            Press(primary);
            Wait(() => VisibleReview() is not null, "physical primary Push opens the actual explicit review");
            var review = VisibleReview()!;
            var lines = Labels(review).ToArray();
            var accept = review.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("gitPublicationConfirm"));
            Require(review.Title is "确认推送" or "Review push" &&
                lines.Any(line => line.Contains(checkout, StringComparison.Ordinal)) &&
                lines.Any(line => line.Contains(tip, StringComparison.Ordinal)) &&
                lines.Any(line => line.Contains(endpoint, StringComparison.Ordinal)) &&
                lines.Count(line => line.Contains("refs/heads/main", StringComparison.Ordinal)) >= 2 &&
                !review.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "GitPublicationStagedFiles") &&
                !accept.IsDefault && accept.IsEffectivelyVisible && accept.IsEffectivelyEnabled,
                "the fresh push-only review names exact checked-out ref, existing tip, local endpoint and destination without staged files");
            Cancel(review);
            Wait(() => !review.IsVisible, "physical Cancel closes the explicit publication review");
            Unchanged(refs);

            // The already displayed action may not silently target a changed
            // endpoint. The original and replacement are empty local folders.
            Git("remote", "set-url", "--push", "origin", other);
            vm.DetailsGitFeedback = "";
            Require(OffersPush(), "the old displayed action is deliberately left unrefreshed");
            Press(primary);
            Wait(() => vm.DetailsGitFeedback.Length > 0 || VisibleReview() is not null,
                "stale action resolves without accepting any publication");
            if (VisibleReview() is { } changedTarget)
            {
                Cancel(changedTarget);
                throw new InvalidOperationException("stale primary must not offer a different push endpoint");
            }
            Require(vm.DetailsGitFeedback is
                "工作区、分支、暂存内容或推送目标已变更。未执行推送，请重新确认。" or
                "The workspace, branch, staged changes, or push target changed. Nothing was pushed; review again.",
                "changed endpoint is refused by the observed primary receipt before any confirmation");
            Unchanged(refs);

            // Restore the literal local endpoint, but remove upstream intent.
            // A cached origin/main ref and remote HEAD are insufficient to
            // infer a new push route for this scoped native implementation.
            Git("remote", "set-url", "--push", "origin", endpoint);
            Git("branch", "--unset-upstream");
            Git("branch", "no-upstream-refresh-marker");
            var markerRefs = Git("show-ref");
            Require(markerRefs.Split('\n').Order(StringComparer.Ordinal).SequenceEqual(
                refs.Split('\n').Append(tip + " refs/heads/no-upstream-refresh-marker").Order(StringComparer.Ordinal)),
                "only the deliberate local marker ref was added");
            var withoutTracking = Observe();
            Require(withoutTracking is { Branch: "main", Remote: "origin", DefaultBranch: "main", HasUpstream: false,
                    DefaultRef: "refs/remotes/origin/main", UpstreamRef: null, Tracking: null, AheadOfDefault: 1 } &&
                withoutTracking.Tip == tip && withoutTracking.DefaultTip == remoteTip && withoutTracking.OwnRemoteTip == remoteTip,
                "the actual local observation still knows the cached default ref but has no configured upstream");
            vm.RefreshThreadDetails();
            Wait(() => vm.DetailsBranches.Contains("no-upstream-refresh-marker") &&
                vm.DetailsCompareRefLabel is "仅工作树" or "Working tree only",
                "the same details refresh observes the local default without upstream");
            Pump(100);
            Require(Git("for-each-ref", "--format=%(upstream)", "refs/heads/main") == "" &&
                Git("rev-parse", "refs/remotes/origin/main") == remoteTip && !OffersPush() && VisibleReview() is null,
                "the cached default alone does not authorize this push-only primary for missing upstream");
            Unchanged(markerRefs);
            Console.WriteLine("Native clean tracked default ahead: Push-only exact local review and cancel, stale endpoint refusal, no upstream inference.");

            bool OffersPush() => Labels(primary).Any(text => text is "Push" or "推送");
            Window? VisibleReview() => owner.OwnedWindows.SingleOrDefault(window => window.IsVisible);
            void Cancel(Window dialog)
            {
                var button = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel);
                Press(button);
                Wait(() => !dialog.IsVisible, "the explicit no-publication cancellation finishes");
            }
            void Unchanged(string expectedRefs) => Require(Git("rev-parse", "HEAD") == tip &&
                Git("rev-parse", "refs/remotes/origin/main") == remoteTip && Git("show-ref") == expectedRefs &&
                Git("ls-files", "--stage") == stage && Git("status", "--porcelain=v1") == "" &&
                !Directory.EnumerateFileSystemEntries(endpoint).Any() && !Directory.EnumerateFileSystemEntries(other).Any(),
                "review and cancellation cannot change commit, cached source, index, files or either local destination");
        }
        finally
        {
            // Closing a pending dialog is not acceptance. No confirm action is ever invoked.
            if (owner is not null)
            {
                foreach (var dialog in owner.OwnedWindows.Where(window => window.IsVisible).ToArray()) dialog.Close();
                owner.Close();
            }
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, []);
            sandbox.Delete(recursive: true);
        }

        GitShippingBranchSnapshot? Observe() => Task.Run(() =>
            new GitWorkspaceService().ObserveShippingBranchAsync(checkout, "main", deadline.Token)).GetAwaiter().GetResult();

        string Seed(string type, string value)
        {
            var input = Path.Combine(sandbox.FullName, "seed");
            File.WriteAllText(input, value);
            return Git("hash-object", "-w", "-t", type, input);
        }

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, deadline.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_OPTIONAL_LOCKS"] = "0",
                    ["GIT_TERMINAL_PROMPT"] = "0"
                })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static IEnumerable<string> Labels(Visual root) => root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "");
        static void Wait(Func<bool> ready, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(12)) Pump(20);
            Require(ready(), description);
        }
        static void Press(Button button)
        {
            Point point = default;
            Wait(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                TopLevel.GetTopLevel(button) is { } host && button.TranslatePoint(
                    new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host) is { } candidate &&
                host.InputHitTest(point = candidate) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                "the exact mounted publication or cancellation button owns the physical hit");
            var host = TopLevel.GetTopLevel(button)!;
            var clicks = 0;
            button.Click += Count;
            try
            {
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump(100);
            }
            finally { button.Click -= Count; }
            Require(clicks == 1, "one physical click reaches the intended action");
            void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => clicks++;
        }
    }
}
