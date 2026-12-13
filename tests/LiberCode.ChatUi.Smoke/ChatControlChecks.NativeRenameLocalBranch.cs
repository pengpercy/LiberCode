using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // GitVcsDriverCore.test.ts:6336. No provider, network, signing or installed hooks.
    internal static void NativeRenameLocalBranch()
    {
        const string taken = "Julius/ABC-123", next = "Julius/ABC-124.v2";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-exact-rename-");
        var repo = fixture.CreateSubdirectory("repo").FullName;
        var prior = Environment.GetEnvironmentVariable("GH_REPO");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, "no-hooks"));
            Git("config", "core.autocrlf", "false");
            var path = Path.Combine(repo, "file.txt");
            File.WriteAllText(path, "base\n");
            Git("add", "--", "file.txt");
            Git("commit", "-qm", "base");
            Git("branch", taken);
            Git("branch", "stable");
            Git("branch", "--set-upstream-to=stable", "main");
            var oid = Git("rev-parse", "HEAD");
            File.WriteAllText(path, "staged\n");
            Git("add", "--", "file.txt");
            File.WriteAllText(path, "dirty\n");
            var index = Path.Combine(repo, ".git", "index");
            var original = File.ReadAllBytes(index);
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, repo) is null, "the only project is our local repo");
            var details = new ThreadDetails { DataContext = vm };
            var window = owner = new Window { Width = 460, Height = 720, Content = details };
            window.Show();
            window.Activate();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" && vm.DetailsBranches.Contains(taken),
                "the picker sees the initial local branch and the conflicting name");
            var trigger = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)trigger.Flyout!;
            var content = (StackPanel)flyout.Content!;

            Attempt(taken);
            VisibleRefusal(taken);
            Check("main", "main", "stable", taken);
            Attempt(next, cancel: true);
            Check("main", "main", "stable", taken);
            Attempt("late", beforeAccept: () => Git("branch", "late"));
            VisibleRefusal("late");
            Check("main", "main", "stable", taken, "late");
            Attempt(next);
            Wait(() => vm.DetailsBranchName == next && vm.DetailsBranches.Contains(next) &&
                !vm.DetailsBranches.Contains("main") && vm.DetailsBranchDisplay == next,
                "the live picker displays the exact returned name, not a normalized or suffixed variant");
            Check(next, next, "stable", taken, "late");
            UncertainReceipt();
            void Attempt(string name, bool cancel = false, Action? beforeAccept = null)
            {
                Press(trigger);
                Wait(() => flyout.IsOpen && content.IsEffectivelyVisible, "the native branch picker opens");
                var search = content.GetVisualDescendants().OfType<TextBox>().Single();
                Require(search.Focus(), "the branch picker text field has focus");
                TopLevel.GetTopLevel(search)!.KeyTextInput(name);
                Wait(() => vm.DetailsBranchSearch == name, "the picker receives the precise requested name");
                Pump(80);
                var action = content.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.Name == "RenameDetailsLocalBranchButton");
                Require(action is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the live local branch picker must offer an explicit rename independently from creation");
                Press(action!);
                Wait(() => !flyout.IsOpen && window.OwnedWindows.Any(d => d.IsVisible), "rename opens its own review");
                var dialog = window.OwnedWindows.Single(d => d.IsVisible);
                Wait(() => dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible &&
                    t.Bounds.Height > 0 && t.Text == "main → " + name), "the full old and new names are visible before confirmation");
                Require(Git("branch", "--show-current") == "main" && Git("branch", "--list", next).Length == 0,
                    "typing or opening the review never renames a branch");
                beforeAccept?.Invoke();
                var decision = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel == cancel);
                Require(!decision.IsDefault, "rename cannot be confirmed by an implicit default");
                // Let the existing manual Open finish first. Once review is under way, neither
                // approval nor refusal may launch the generic diff, tracking or status refresh.
                Wait(() => vm.DetailsLocalBranchOccupancy.ContainsKey("main"), "manual picker completed its checkout observation");
                var field = typeof(MainWindowViewModel).GetField("_gitWorkspace", hidden)!;
                var saved = field.GetValue(vm);
                var commands = new System.Collections.Concurrent.ConcurrentQueue<string>();
                field.SetValue(vm, new LiberCode.Core.Git.GitWorkspaceService(new ProjectMachine(
                    command: (_, executable, args, _, _, _) =>
                    {
                        commands.Enqueue(executable + " " + args.FirstOrDefault());
                        return Task.FromResult((1, "", "inert details probe"));
                    })));
                try
                {
                    Press(decision);
                    Wait(() => !dialog.IsVisible && trigger.IsEffectivelyEnabled, "the dialog decision finishes the local request");
                    Require(commands.IsEmpty, "the rename result does not launch a generic workspace refresh: " +
                        string.Join(", ", commands));
                }
                finally { field.SetValue(vm, saved); }
            }

            void UncertainReceipt()
            {
                // Simulate an inconclusive write receipt, never an actual publication. Only
                // the new branch query at the end runs against the disposable checkout.
                var field = typeof(MainWindowViewModel).GetField("_gitWorkspace", hidden)!;
                var saved = field.GetValue(vm);
                var calls = 0;
                field.SetValue(vm, new LiberCode.Core.Git.GitWorkspaceService(new ProjectMachine(
                    command: (_, _, _, _, _, _) =>
                    {
                        Interlocked.Increment(ref calls);
                        return Task.FromResult((1, "", "inert observation"));
                    })));
                try
                {
                    vm.DetailsBranchBehindUpstream = vm.DetailsOfferLocalCommit = vm.DetailsCleanAhead = true;
                    typeof(MainWindowViewModel).GetMethod("ApplyRenameReceipt", hidden)!.Invoke(vm, [next, null]);
                    var primary = details.FindControl<Button>("DetailsCommitAndPushButton")!;
                    Wait(() => !vm.DetailsCanPush && !vm.DetailsCanInvokePrimaryPublication && !primary.IsEffectivelyEnabled &&
                        !vm.DetailsBranchBehindUpstream && !vm.DetailsOfferLocalCommit && !vm.DetailsCleanAhead,
                        "an uncertain rename invalidates both the old commit shortcut and old push state");
                    var dropdown = details.FindControl<Button>("GitActionsDropdownButton")!;
                    Press(dropdown);
                    var panel = (StackPanel)((Flyout)dropdown.Flyout!).Content!;
                    foreach (var id in new[] { "DetailsSelectedCommitButton", "DetailsInitialCommitButton",
                        "DetailsPushOnlyButton", "DetailsResumePushButton", "DetailsCreatePullRequestButton" })
                    {
                        var action = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == id);
                        Require(action.IsEffectivelyVisible && !action.IsEffectivelyEnabled, id + " is blocked until re-observation");
                    }
                    dropdown.Flyout!.Hide();
                    var reached = 0;
                    Func<bool> denied = () => { reached++; return false; };
                    void Blocked(string method, params object?[] input)
                    {
                        var call = (Task)typeof(MainWindowViewModel).GetMethod(method, hidden)!.Invoke(vm, input)!;
                        Require(call.IsCompletedSuccessfully && reached == 0, method + " stopped before planning any publication");
                    }
                    Blocked("PublishDetailsAsync", true, null, denied);
                    Blocked("PublishDetailsAsync", false, null, denied);
                    Blocked("ContinueDetailsPublicationAsync", false, null, null, denied);
                    Blocked("ContinueDetailsPublicationAsync", true, null, null, denied);
                    Blocked("CreateDetailsSelectedCommitAsync", null, denied);
                    Blocked("CreateDetailsInitialCommitAsync", null, denied);
                    Require(calls == 0 && !window.OwnedWindows.Any(w => w.IsVisible), "no probes or publication prompts");
                    var failed = (Task)typeof(MainWindowViewModel).GetMethod("RefreshDetailsBranchPickerAsync", hidden)!.Invoke(vm, null)!;
                    Wait(() => failed.IsCompletedSuccessfully, "failed read ended");
                    Require(calls > 0 && !vm.DetailsCanPush && !primary.IsEffectivelyEnabled,
                        "a failed observation does not resolve an uncertain checkout");
                }
                finally { field.SetValue(vm, saved); }
                Press(trigger);
                Wait(() => flyout.IsOpen && vm.DetailsBranchName == next && vm.DetailsCanPush &&
                    vm.DetailsCanInvokePrimaryPublication, "a fresh same-checkout observation restores normal publication");
                flyout.Hide();
                Check(next, next, "stable", taken, "late");
            }

            void VisibleRefusal(string name) => Wait(() => vm.DetailsGitFeedback.Contains(name, StringComparison.Ordinal) &&
                details.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible &&
                    t.Bounds.Height > 0 && t.Text == vm.DetailsGitFeedback), "the colliding target is visibly refused");

            void Check(string current, params string[] names)
            {
                Require(Git("branch", "--show-current") == current &&
                    Git("for-each-ref", "--format=%(refname)", "refs/heads").Split('\n')
                        .Order(StringComparer.Ordinal).SequenceEqual(names.Select(n => "refs/heads/" + n).Order(StringComparer.Ordinal)),
                    "only the exact expected local refs exist");
                Require(Git("rev-parse", "HEAD") == oid && Git("rev-parse", "refs/heads/" + taken) == oid &&
                    Git("config", "--get", "branch." + current + ".remote") == "." &&
                    Git("config", "--get", "branch." + current + ".merge") == "refs/heads/stable" &&
                    Git("remote") == "" && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")) &&
                    original.AsSpan().SequenceEqual(File.ReadAllBytes(index)) && File.ReadAllText(path) == "dirty\n",
                    "the tip, existing upstream, index bytes and dirty text survive without a fetch");
            }
        }
        finally
        {
            owner?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", prior);
            fixture.Delete(recursive: true);
        }

        static void Press(Button button)
        {
            Point point = default;
            Wait(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds is { Width: > 0, Height: > 0 } &&
                TopLevel.GetTopLevel(button) is { } host &&
                button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host) is { } target &&
                host.InputHitTest(point = target) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                "the branch button owns its live pointer hit");
            var surface = TopLevel.GetTopLevel(button)!;
            surface.MouseMove(point);
            surface.MouseDown(point, MouseButton.Left);
            surface.MouseUp(point, MouseButton.Left);
            Pump(80);
        }

        string Git(params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var command = new ProcessStartInfo("git") { WorkingDirectory = repo };
            foreach (var key in command.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                command.Environment.Remove(key);
            command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            command.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            command.Environment["GIT_ALLOW_PROTOCOL"] = "";
            command.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            foreach (var arg in args) command.ArgumentList.Add(arg);
            var result = Task.Run(() => ProjectMachine.RunProcessAsync(command, null, limit.Token)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(ready(), message);
        }
    }
}
