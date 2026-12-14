using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRemoteBranchSwitch(bool duplicatePickerOnly = false)
    {
        var root = Directory.CreateTempSubdirectory("libercode-remote-branch-switch-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var repo = root.CreateSubdirectory("repo").FullName;
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(repo, ".git", "no-hooks"));
            var readme = Path.Combine(repo, "README.md");
            File.WriteAllText(readme, "baseline\n");
            Git("add", "--", "README.md");
            Git("commit", "-qm", "baseline");
            var head = Git("rev-parse", "HEAD");
            Git("remote", "add", "upstream", Path.Combine(root.FullName, "offline-upstream"));
            Git("remote", "add", "origin", Path.Combine(root.FullName, "offline-origin"));
            // Only the picker fixture needs feature/… refs alongside the existing branch.
            var existingBranch = duplicatePickerOnly ? "feature/base" : "feature";
            Git("update-ref", $"refs/remotes/upstream/{existingBranch}", head);
            Git("update-ref", $"refs/remotes/origin/{existingBranch}", head);
            Git("update-ref", "refs/remotes/upstream/new-topic", head);
            Git("switch", "-qc", existingBranch);
            Git("commit", "--allow-empty", "-qm", "local feature work");
            var local = Git("rev-parse", "HEAD");
            Git("switch", "-q", "main");
            Git("switch", "-qc", "blocked-fixture");
            File.WriteAllText(readme, "different revision in the remote topic\n");
            Git("commit", "-qam", "remote topic changes README");
            Git("update-ref", "refs/remotes/upstream/blocked", "HEAD");
            Git("switch", "-q", "main");
            Git("branch", "-D", "blocked-fixture");
            File.WriteAllText(readme, "Uncommitted work\n");
            var index = Path.Combine(repo, ".git", "index");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, repo) is null, "temporary checkout is selected");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 450, Height = 620, Content = details };
            window.Show();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" && vm.DetailsBranches.Contains(existingBranch),
                "the native picker sees the real local checkout and its existing feature");
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;

            if (duplicatePickerOnly)
            {
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm.Settings, null);
                Git("branch", "review/demo", head);
                Git("update-ref", "refs/remotes/origin/review/demo", head);
                Git("update-ref", "refs/remotes/upstream/review/demo", head);
                Git("update-ref", "refs/remotes/origin/review/remote-only", head);
                // Case-only differences live in distinct refs/heads and refs/remotes directories.
                Git("branch", "review/Casing", head);
                Git("update-ref", "refs/remotes/origin/review/casing", head);
                Git("branch", "review/demo-topic", head);
                Git("branch", "review/demo\u00a0topic", head);
                Git("branch", "feature/ΟΣΑ", head);
                foreach (var branch in new[] { "review/demo-topic", "feature/ΟΣΑ" })
                {
                    Git("update-ref", $"refs/remotes/origin/{branch}", head);
                    Git("update-ref", $"refs/remotes/upstream/{branch}", head);
                }
                var refs = Git("for-each-ref", "--format=%(refname):%(objectname)");
                var initialIndex = File.ReadAllBytes(index);

                flyout.ShowAt(picker);
                Wait(() => HasVisibleChoice("review/demo") && HasVisibleChoice("upstream/review/demo") &&
                    HasVisibleChoice("origin/review/remote-only") && HasVisibleChoice("review/Casing") &&
                    HasVisibleChoice("origin/review/casing"),
                    "the native menu renders the actual local, other-remote, case-variant and remote-only choices together");
                Require(!HasVisibleChoice("origin/review/demo"),
                    "the native menu hides only the exact origin counterpart of an existing local branch");

                var search = content.GetVisualDescendants().OfType<TextBox>().Single();
                search.Text = "origin/review/demo";
                Wait(() => vm.DetailsBranchSearch == "origin/review/demo" &&
                    !HasVisibleChoice("upstream/review/demo") && !HasVisibleChoice("origin/review/remote-only"),
                    "the actual search text filters the visible picker rows");
                Require(!HasVisibleChoice("origin/review/demo"),
                    "search does not resurrect the deduplicated origin choice");
                search.Text = "origin/review/casing";
                Wait(() => HasVisibleChoice("origin/review/casing"),
                    "search still finds the independent remote ref whose local counterpart differs by case");

                // The creation suggestion is intentionally hidden on an exact collision.
                // The already-existing choice must remain reachable under the same input.
                search.Text = "  review/demo   topic  ";
                Wait(() => vm.DetailsBranchSearch == search.Text && !HasVisibleChoice("origin/review/casing") &&
                    HasVisibleChoice("review/demo-topic") && HasVisibleChoice("upstream/review/demo-topic") &&
                    !HasVisibleChoice("origin/review/demo-topic") && !HasVisibleChoice("review/demo\u00a0topic") &&
                    !vm.CanCreateDetailsLocalBranch,
                    "a spaced branch query reveals the existing dashed local and remote refs instead of an empty picker");
                search.Text = "UPSTREAM/REVIEW/demo   top";
                Wait(() => HasVisibleChoice("upstream/review/demo-topic") && !HasVisibleChoice("review/demo-topic"),
                    "a normalized remote-only prefix still searches the entire qualified ref");
                search.Text = "review/demo\u00a0";
                Wait(() => HasVisibleChoice("review/demo\u00a0topic") && !HasVisibleChoice("review/demo-topic") &&
                    !HasVisibleChoice("review/demo"), "a trailing nonbreaking space is a literal part of the Git search");
                foreach (var query in new[] { "feature/ος", "feature/οσ" })
                {
                    search.Text = query;
                    Wait(() => vm.DetailsBranchSearch == query && HasVisibleChoice("feature/ΟΣΑ") &&
                        HasVisibleChoice("upstream/feature/ΟΣΑ") && !HasVisibleChoice("origin/feature/ΟΣΑ") &&
                        !HasVisibleChoice("review/demo\u00a0topic"),
                        "both Greek sigma forms preserve original local and remote labels and exact origin deduplication");
                }

                flyout.Hide();
                Wait(() => !flyout.IsOpen, "the previous branch picker closes");
                Git("branch", "-D", "review/demo");
                flyout.ShowAt(picker);
                Wait(() => HasVisibleChoice("origin/review/demo") && !HasVisibleChoice("review/demo"),
                    "the same origin branch reappears as a remote-only option after an independent local ref deletion");
                var after = Git("for-each-ref", "--format=%(refname):%(objectname)");
                Require(refs.Split('\n').Where(line => !line.StartsWith("refs/heads/review/demo:", StringComparison.Ordinal))
                        .SequenceEqual(after.Split('\n')) && Git("symbolic-ref", "HEAD") == "refs/heads/main" &&
                        Git("rev-parse", "HEAD") == head && File.ReadAllText(readme) == "Uncommitted work\n" &&
                        initialIndex.SequenceEqual(File.ReadAllBytes(index)) && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                    "picker presentation never rewrites checkout, refs, uncommitted bytes, or index");
                return;
            }


            foreach (var existingTracking in new[] { "", "refs/remotes/origin/feature" })
            {
                if (existingTracking.Length != 0)
                    Git("branch", "--set-upstream-to=origin/feature", "feature");
                var originalIndex = File.ReadAllBytes(index);
                OpenChoice("upstream/feature", remote: true);
                Wait(() => !string.IsNullOrEmpty(vm.DetailsGitFeedback),
                    "the real remote branch action reports a conflicting existing local branch");
                Require(Git("symbolic-ref", "HEAD") == "refs/heads/main" && Git("rev-parse", "HEAD") == head &&
                    Git("rev-parse", "feature") == local &&
                    Git("for-each-ref", "--format=%(upstream)", "refs/heads/feature") == existingTracking &&
                    File.ReadAllText(readme) == "Uncommitted work\n" && originalIndex.SequenceEqual(File.ReadAllBytes(index)),
                    "a conflicting remote choice does not detach, retarget, rewrite local work or alter staging");

                OpenChoice("feature", remote: false);
                Wait(() => vm.DetailsBranchName == "feature", "the separate local choice still selects the existing feature");
                Require(Git("symbolic-ref", "HEAD") == "refs/heads/feature" && Git("rev-parse", "HEAD") == local,
                    "the local choice stays a normal attached checkout");
                Git("switch", "-q", "main");
                vm.RefreshThreadDetails();
                Wait(() => vm.DetailsBranchName == "main", "the presenter observes the fixture's genuine checkout reset");
            }

            var indexBeforeOverwriteRefusal = File.ReadAllBytes(index);
            OpenChoice("upstream/blocked", remote: true);
            Wait(() => !string.IsNullOrEmpty(vm.DetailsGitFeedback), "a normal remote choice keeps the dirty-worktree warning");
            Require(Git("symbolic-ref", "HEAD") == "refs/heads/main" &&
                Git("for-each-ref", "--format=%(refname)", "refs/heads/blocked") == "" &&
                File.ReadAllText(readme) == "Uncommitted work\n" && indexBeforeOverwriteRefusal.SequenceEqual(File.ReadAllBytes(index)),
                "a dirty overwrite refusal neither creates the remote local branch nor loses edits");

            OpenChoice("upstream/new-topic", remote: true);
            Wait(() => vm.DetailsBranchName == "new-topic", "a non-conflicting remote branch creates its tracking checkout");
            Require(Git("symbolic-ref", "HEAD") == "refs/heads/new-topic" &&
                Git("for-each-ref", "--format=%(upstream)", "refs/heads/new-topic") == "refs/remotes/upstream/new-topic" &&
                File.ReadAllText(readme) == "Uncommitted work\n" && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "the remote action selects only its exact existing tracking ref and leaves uncommitted files alone");
            Git("commit", "--allow-empty", "-qm", "ahead of the same tracked remote");
            var ahead = Git("rev-parse", "HEAD");
            Git("switch", "-q", "main");
            vm.RefreshThreadDetails();
            Wait(() => vm.DetailsBranchName == "main", "the fixture returns to the original branch again");
            OpenChoice("upstream/new-topic", remote: true);
            Wait(() => vm.DetailsBranchName == "new-topic", "the previously created same-tracking branch can be selected again");
            Require(Git("rev-parse", "HEAD") == ahead, "same-tracking selection preserves legitimate local-only commits");

            bool HasVisibleChoice(string label) => content.GetVisualDescendants().OfType<Button>()
                .Any(button => button.IsEffectivelyVisible && button.Content is string text && text == label);

            void OpenChoice(string label, bool remote)
            {
                flyout.ShowAt(picker);
                ItemsControl? list = null;
                if (remote)
                    Wait(() => (list = content.GetVisualDescendants().OfType<ItemsControl>()
                        .FirstOrDefault(items => items.Name == "DetailsRemoteBranches")) is not null,
                        "the native branch picker offers explicit remote-tracking choices");
                Button? choice = null;
                Wait(() => (choice = (list as Control ?? content).GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible && button.Content is string text && text == label)) is not null,
                    "the branch picker renders the exact requested local or remote ref");
                choice!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            string Git(params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token,
                    environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, result.StdErr);
                return result.StdOut.TrimEnd('\r', '\n');
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }

        static void Wait(Func<bool> predicate, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(predicate(), reason);
        }
    }
}
