using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ThreadSharedCheckoutGuard()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-checkout-guard-");
        MainWindowViewModel? workspace = null;
        try
        {
            var repo = dir.CreateSubdirectory("repo").FullName;
            var nested = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
            var separate = Path.Combine(dir.FullName, "separate");
            Git(repo, "init", "-b", "fixture");
            Git(repo, "config", "user.name", "Fixture");
            Git(repo, "config", "user.email", "fixture@example.invalid");
            Git(repo, "config", "commit.gpgsign", "false");
            File.WriteAllText(Path.Combine(repo, "README"), "fixture");
            Git(repo, "add", "README");
            Git(repo, "commit", "-m", "seed");
            Git(repo, "branch", "next");
            Git(repo, "worktree", "add", "-b", "separate", separate);

            var engine = new InMemoryOrchestrationEngine();
            workspace = new MainWindowViewModel(engine);
            Require(AddLocalProjectFixture(workspace, repo) is null, "disposable checkout is selected");
            var nestedProject = new ProjectOption("nested-fixture", "Nested", "Local", nested);
            var separateProject = new ProjectOption("sibling-fixture", "Sibling", "Local", separate);
            workspace.Projects.Add(nestedProject);
            workspace.Projects.Add(separateProject);
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture-model", "");
            var blocker = engine.CreateThread(nestedProject.Id, nestedProject.Name, "Nested busy fixture", model);
            var sibling = engine.CreateThread(separateProject.Id, separateProject.Name, "Other checkout fixture", model);
            SetRow(blocker with { Status = ThreadStatus.Running });
            SetRow(sibling with { Status = ThreadStatus.Running });

            Switch();
            Require(Git(repo, "branch", "--show-current") == "fixture" &&
                    workspace.DetailsGitFeedback.Contains("Nested busy fixture", StringComparison.Ordinal),
                "a running nested thread blocks branch switch and is named in feedback");

            SetRow(blocker with { Status = ThreadStatus.Waiting });
            Switch();
            Require(Git(repo, "branch", "--show-current") == "fixture" &&
                    workspace.DetailsGitFeedback.Contains("Nested busy fixture", StringComparison.Ordinal),
                "a waiting thread still owns the shared checkout");

            SetRow(blocker with { Status = ThreadStatus.Idle });
            Switch();
            Require(Git(repo, "branch", "--show-current") == "next",
                "an active sibling worktree does not lock a different checkout");

            void Switch()
            {
                var operation = workspace.SwitchDetailsBranchCommand.ExecuteAsync("next");
                var timeout = Stopwatch.StartNew();
                while (!operation.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
                Require(operation.IsCompleted, "the branch-switch command completed");
                operation.GetAwaiter().GetResult();
            }

            void SetRow(ThreadRecord thread)
            {
                for (var index = 0; index < workspace.Threads.Count; index++)
                {
                    if (workspace.Threads[index].ThreadId != thread.ThreadId) continue;
                    workspace.Threads[index] = thread;
                    return;
                }
                workspace.Threads.Add(thread);
            }
        }
        finally
        {
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(workspace, null);
            dir.Delete(recursive: true);
        }

        static string Git(string root, params string[] args)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Git fixture failed to start.");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            Require(process.WaitForExit(5000) && process.ExitCode == 0, $"fixture Git command succeeded: {stderr}");
            return stdout.Trim();
        }
    }
}
