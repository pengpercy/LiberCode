using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFeatureBranchNameSuggestion()
    {
        const string phrase = "fix toast copy", occupied = "feature/fix-toast-copy";
        const string candidate = occupied + "-3";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-local-feature-branch-offer-");
        var repo = fixture.CreateSubdirectory("repo").FullName;
        var previous = Environment.GetEnvironmentVariable("GH_REPO");
        var priorLocks = Environment.GetEnvironmentVariable("GIT_OPTIONAL_LOCKS");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GIT_OPTIONAL_LOCKS", "0");
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, "no-hooks"));
            Git("config", "core.autocrlf", "false");
            var tracked = Path.Combine(repo, "file.txt");
            File.WriteAllText(tracked, "committed\n");
            Git("add", "--", "file.txt");
            Git("commit", "-qm", "base");
            Git("branch", occupied);
            Git("branch", occupied + "-2");
            File.WriteAllText(tracked, "staged\n");
            Git("add", "--", "file.txt");
            File.WriteAllText(tracked, "working tree\n");
            var index = Path.Combine(repo, ".git", "index");
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, repo) is null, "native branch details own the actual fixture checkout");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 480, Height = 760, Content = details };
            window.Show();
            window.Activate();
            var trigger = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)trigger.Flyout!;
            var contents = (StackPanel)flyout.Content!;
            WaitFor(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" &&
                vm.DetailsBranches.Contains(occupied) && vm.DetailsBranches.Contains(occupied + "-2"),
                "initial actual branch inventory contains the frozen occupied choices");
            PressBranchControl(trigger);
            WaitFor(() => flyout.IsOpen && vm.DetailsLocalBranchOccupancy.ContainsKey("main"),
                "the real branch picker is open and its local observation completed");
            var search = contents.Children.OfType<TextBox>().Single();
            WaitFor(() => search.IsEffectivelyVisible && search.Bounds.Width > 0 && search.Focus(),
                "the actual branch flyout's search receives keyboard input");
            TopLevel.GetTopLevel(search)!.KeyTextInput(phrase);
            WaitFor(() => search.Text == phrase && vm.DetailsBranchSearch == phrase,
                "the existing branch search owns the exact frozen phrase");
            var refs = Git("for-each-ref", "--format=%(refname) %(objectname)");
            var head = Git("rev-parse", "HEAD");
            var branch = Git("symbolic-ref", "HEAD");
            var worktrees = Git("worktree", "list", "--porcelain");
            var originalIndex = File.ReadAllBytes(index);
            var diff = Git("diff", "--no-ext-diff", "HEAD");
            var suggest = contents.Children.OfType<Button>()
                .SingleOrDefault(button => button.Name == "SuggestDetailsFeatureBranchButton" && button.IsEffectivelyVisible)
                ?? throw new InvalidOperationException("W1038 red: the actual branch flyout with a typed phrase must offer a collision-safe name.");
            PressBranchControl(suggest);
            WaitFor(() => flyout.IsOpen && search.Text == candidate && vm.DetailsBranchSearch == candidate &&
                contents.Children.OfType<Button>().Any(button => button.Name == "CreateDetailsLocalBranchButton" &&
                    button.IsEffectivelyVisible && button.Content?.ToString()?.Contains(candidate, StringComparison.Ordinal) == true),
                "the only proposed creation is the exact -3 branch, still awaiting explicit Create");
            Require(Git("for-each-ref", "--format=%(refname) %(objectname)") == refs &&
                Git("rev-parse", "HEAD") == head && Git("symbolic-ref", "HEAD") == branch &&
                Git("worktree", "list", "--porcelain") == worktrees && Git("diff", "--no-ext-diff", "HEAD") == diff &&
                File.ReadAllBytes(index).SequenceEqual(originalIndex) && File.ReadAllText(tracked) == "working tree\n",
                "suggesting changes no ref, HEAD, index, worktree registration or source bytes");
            Console.WriteLine("Native feature branch name: exact collision-safe -3 proposed from real refs without Git mutations.");

            static void PressBranchControl(Button button)
            {
                Point point = default;
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds is { Width: > 0, Height: > 0 } && TopLevel.GetTopLevel(button) is { } hitHost &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), hitHost) is { } candidatePoint &&
                    hitHost.InputHitTest(point = candidatePoint) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                    "actual branch action owns its native pointer hit");
                var host = TopLevel.GetTopLevel(button)!;
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump(80);
            }
            string Git(params string[] arguments)
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(key);
                start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
                start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                foreach (var arg in arguments) start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!;
                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(3000) || process.ExitCode != 0) throw new InvalidOperationException(error);
                return output;
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", previous);
            Environment.SetEnvironmentVariable("GIT_OPTIONAL_LOCKS", priorLocks);
            fixture.Delete(recursive: true);
        }
    }
}
