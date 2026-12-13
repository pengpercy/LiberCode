using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // sharedCheckoutGuard.test.ts:156. The requester is inside src, not
    // at the root. Only the busy thread states are simulated.
    internal static void NativeBusyParentCheckout()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var temp = Directory.CreateTempSubdirectory("libercode-busy-parent-");
        var repo = temp.CreateSubdirectory("repo").FullName;
        var child = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
        var peer = Path.Combine(temp.FullName, "peer");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            Git(repo, "init", "-qb", "main");
            Git(repo, "config", "user.name", "Fixture");
            Git(repo, "config", "user.email", "fixture@example.invalid");
            Git(repo, "config", "commit.gpgsign", "false");
            Git(repo, "config", "core.autocrlf", "false");
            Git(repo, "config", "core.hooksPath", Path.Combine(temp.FullName, "no-hooks"));
            var edited = Path.Combine(child, "local.txt");
            var version = Path.Combine(repo, "version.txt");
            File.WriteAllText(edited, "seed\n");
            File.WriteAllText(version, "original\n");
            Git(repo, "add", "--", "src/local.txt", "version.txt");
            Git(repo, "commit", "-qm", "original");
            var original = Git(repo, "rev-parse", "HEAD");
            Git(repo, "switch", "-qc", "next");
            File.WriteAllText(version, "target\n");
            Git(repo, "commit", "-qam", "target");
            var target = Git(repo, "rev-parse", "HEAD");
            Git(repo, "switch", "-q", "main");
            Git(repo, "worktree", "add", "-q", "-b", "sibling", peer, original);
            File.WriteAllText(edited, "staged\n");
            Git(repo, "add", "--", "src/local.txt");
            File.WriteAllText(edited, "unsaved\n");
            var staged = Git(repo, "ls-files", "--stage", "--", "src/local.txt");
            var refs = Git(repo, "show-ref");

            var engine = new InMemoryOrchestrationEngine();
            var vm = workspace = new MainWindowViewModel(engine);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, child) is null && vm.IsProjectDraftOpen && vm.DraftProject?.Location == child,
                "the requester is the real src subdirectory, not the parent project");
            // Identical display names, different local checkout roots, same common Git directory.
            var sibling = new ProjectOption("sibling", "src", "local", peer);
            var parent = new ProjectOption("parent", "src", "local", repo);
            vm.Projects.Add(sibling);
            vm.Projects.Add(parent);
            var unrelated = engine.CreateThread(sibling.Id, sibling.Name, "independent owner", Selection);
            var blocker = engine.CreateThread(parent.Id, parent.Name, "local running", Selection);
            vm.Threads.Add(unrelated with { Status = ThreadStatus.Running });
            vm.Threads.Add(blocker with { Status = ThreadStatus.Running });

            var details = new ThreadDetails { DataContext = vm };
            var owner = window = new Window { Width = 540, Height = 720, Content = details };
            owner.Show();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" && vm.DetailsBranches.Contains("next"),
                "Thread Details loads the local branches through the subdirectory");
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;
            Attempt("local running");
            SetOwner(ThreadStatus.Waiting, "local waiting");
            Attempt("local waiting");
            SetOwner(ThreadStatus.Idle, "local idle");
            Attempt(null);

            void SetOwner(ThreadStatus status, string title)
            {
                var current = vm.Threads.Single(row => row.ThreadId == blocker.ThreadId);
                vm.Threads[vm.Threads.IndexOf(current)] = current with { Status = status, Title = title };
            }

            void Attempt(string? expectedOwner)
            {
                Require(typeof(MainWindowViewModel).GetProperty("InspectorWorkingDirectory", hidden)!.GetValue(vm) is string root &&
                    root == child && Git(root, "rev-parse", "--show-prefix") == "src/",
                    "the actual switch starts in the child directory");
                var prior = vm.SwitchDetailsBranchCommand.ExecutionTask;
                Click(owner, picker);
                Button? choice = null;
                Wait(() => flyout.IsOpen &&
                    vm.DetailsLocalBranchOccupancy.GetValueOrDefault("sibling") == DetailsBranchOccupancy.OtherCheckout &&
                    (choice = content.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                        b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Bounds.Height > 0 && b.Content is "next")) is not null,
                    "the open picker has checked sibling occupancy and rendered the unoccupied branch");
                var button = choice!;
                var host = TopLevel.GetTopLevel(button)!;
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
                Require(host.InputHitTest(point) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                    "the exact local branch choice owns the pointer hit");
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Wait(() => !flyout.IsOpen && vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } task &&
                    !ReferenceEquals(task, prior), "a fresh branch switch request settled from the actual picker");
                if (expectedOwner is not null)
                {
                    Wait(() => vm.DetailsGitFeedback.Contains(expectedOwner, StringComparison.Ordinal) &&
                        details.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                            label.Bounds.Height > 0 && label.Text == vm.DetailsGitFeedback),
                        "the visible refusal names the owning thread: " + expectedOwner);
                    Require(!vm.DetailsGitFeedback.Contains(unrelated.Title, StringComparison.Ordinal) &&
                        Git(child, "symbolic-ref", "HEAD") == "refs/heads/main" && Git(repo, "rev-parse", "HEAD") == original &&
                        File.ReadAllText(version) == "original\n", "the named parent blocks the switch without moving HEAD or files");
                }
                else
                    Require(vm.DetailsBranchName == "next" && vm.DetailsGitFeedback == "" &&
                        Git(child, "symbolic-ref", "HEAD") == "refs/heads/next" && Git(repo, "rev-parse", "HEAD") == target &&
                        File.ReadAllText(version) == "target\n", "the independent running checkout alone does not block the switch");

                Require(vm.Threads.Any(t => t.ThreadId == unrelated.ThreadId && t.Status == ThreadStatus.Running) &&
                    Git(peer, "symbolic-ref", "HEAD") == "refs/heads/sibling" && Git(peer, "rev-parse", "HEAD") == original &&
                    Git(repo, "show-ref") == refs && Git(repo, "ls-files", "--stage", "--", "src/local.txt") == staged &&
                    File.ReadAllText(edited) == "unsaved\n" && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                    "both requests and the allowed switch preserve the independent checkout, staged blob, draft bytes and refs");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            temp.Delete(recursive: true);
        }

        string Git(string directory, params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> predicate, string message)
        {
            var clock = Stopwatch.StartNew();
            while (!predicate() && clock.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(predicate(), message);
        }
    }
}
