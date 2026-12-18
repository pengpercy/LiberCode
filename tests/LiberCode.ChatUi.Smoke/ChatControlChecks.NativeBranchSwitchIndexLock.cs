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
    internal static void NativeBranchSwitchIndexLock()
    {
        // Native branch-switch presentation of the same trusted index-lock category;
        // the upstream restore command itself requires separate exact Core evidence.
        const string held = "held by another process\n";
        const string en = "Git's index is locked. Wait for other Git operations to finish, then try again.";
        const string zh = "Git 索引已锁定。请等待其他 Git 操作完成后重试。";
        var fixture = Directory.CreateTempSubdirectory("libercode-branch-index-lock-");
        var repo = fixture.CreateSubdirectory("repo").FullName;
        var readme = Path.Combine(repo, "README.md");
        var marker = Path.Combine(repo, "branch-marker.txt");
        var gitDir = Path.Combine(repo, ".git");
        var lockPath = Path.Combine(gitDir, "index.lock");
        var prior = Environment.GetEnvironmentVariable("GH_REPO");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            var hooks = fixture.CreateSubdirectory("empty-hooks").FullName;
            Git("init", "-qb", "fixture-main");
            Git("config", "core.hooksPath", hooks);
            File.WriteAllText(readme, "before\n");
            File.WriteAllText(marker, "main\n");
            Git("add", "--", "README.md", "branch-marker.txt");
            Commit("base");
            Git("switch", "-qc", "fixture-target");
            File.WriteAllText(marker, "target\n");
            Git("add", "--", "branch-marker.txt");
            Commit("target");
            Git("switch", "-q", "fixture-main");
            File.WriteAllText(readme, "after\n");
            var beforeHead = Git("rev-parse", "HEAD");
            var beforeIndex = File.ReadAllBytes(Path.Combine(gitDir, "index"));
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, repo) is null, "the real Details surface owns this local fixture only");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 480, Height = 760, Content = details };
            window.Show();
            window.Activate();
            Await(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "fixture-main" &&
                vm.DetailsBranches.Contains("fixture-target"), "both real local branch identities are mounted");
            var trigger = details.FindControl<Button>("BranchDropdownButton")!;
            var popup = (Flyout)trigger.Flyout!;
            var content = (StackPanel)popup.Content!;
            using (var own = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                own.Write(System.Text.Encoding.UTF8.GetBytes(held));
            Choose();
            Await(() => !string.IsNullOrEmpty(vm.DetailsGitFeedback), "the physical branch switch returned real Git feedback");
            Require(Git("symbolic-ref", "--short", "HEAD") == "fixture-main" && Git("rev-parse", "HEAD") == beforeHead &&
                File.ReadAllBytes(Path.Combine(gitDir, "index")).SequenceEqual(beforeIndex) &&
                File.ReadAllText(lockPath) == held && File.ReadAllText(readme) == "after\n" &&
                File.ReadAllText(marker) == "main\n", "Git and independent file reads confirm the lock refused all changes");
            Console.WriteLine("W1108 native preflight: actual local branch switch met an owned index lock; HEAD, index and file bytes stayed unchanged.");
            var feedback = vm.DetailsGitFeedback;
            Require(feedback is en or zh,
                "W1108 red: mounted branch switch must explain the actual Git index lock without exposing a private path.");
            Await(() => details.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.IsEffectivelyVisible && label.Text == feedback), "the safe retry advice is visible in native Details");
            File.Delete(lockPath); // this test exclusively created it and just authenticated its unchanged sentinel
            Choose();
            Await(() => vm.DetailsBranchName == "fixture-target" && vm.DetailsGitFeedback.Length == 0,
                "a second physical choice succeeds only after the test releases its own lock");
            Require(Git("symbolic-ref", "--short", "HEAD") == "fixture-target" && File.ReadAllText(marker) == "target\n" &&
                File.ReadAllText(readme) == "after\n" && !File.Exists(lockPath), "independent Git proves authorized retry and unchanged unsaved file");
            Console.WriteLine("W1108 native index lock: exact safe advice, no mutation while locked, and explicit successful retry.");
            void Choose()
            {
                Press(trigger);
                Button? choice = null;
                Await(() => (choice = content.GetVisualDescendants().OfType<Button>().SingleOrDefault(item =>
                    item.IsEffectivelyVisible && item.IsEffectivelyEnabled && item.Content is string label &&
                    label == "fixture-target")) is not null, "the exact enabled local branch is visible in the real picker");
                Press(choice!);
            }

            void Commit(string message) => Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "-qm", message);
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", prior);
            fixture.Delete(recursive: true);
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
            Require(result.ExitCode == 0, "the independent local Git check succeeded: " + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Press(Button button)
        {
            Point point = default;
            Await(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Bounds is { Width: > 0, Height: > 0 } && TopLevel.GetTopLevel(button) is { } host &&
                button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host) is { } target &&
                host.InputHitTest(point = target) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                "the selected branch control owns its live pointer hit");
            var surface = TopLevel.GetTopLevel(button)!;
            surface.MouseMove(point);
            surface.MouseDown(point, MouseButton.Left);
            surface.MouseUp(point, MouseButton.Left);
        }

        static void Await(Func<bool> ready, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(ready(), message);
        }
    }
}
