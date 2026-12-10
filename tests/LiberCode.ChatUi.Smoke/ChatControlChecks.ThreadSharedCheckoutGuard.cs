using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ThreadSharedCheckoutGuard()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-checkout-guard-");
        MainWindowViewModel? workspace = null;
        SqliteOrchestrationEngine? engine = null;
        try
        {
            var taskScope = dir.CreateSubdirectory("task-container").FullName;
            var repo = Directory.CreateDirectory(Path.Combine(taskScope, "repo")).FullName;
            var tools = Directory.CreateDirectory(Path.Combine(taskScope, "tools")).FullName;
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

            engine = new SqliteOrchestrationEngine(Path.Combine(dir.FullName, "fixture.db"));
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

            Git(repo, "checkout", "fixture");
            Git(tools, "init", "-b", "fixture-tools");
            var managed = new ProjectOption("managed-fixture", "Managed multi-repository task", "Local", taskScope);
            workspace.Projects.Add(managed);
            engine.WriteManagedWorktree(managed.Id, new ManagedProjectWorktree(taskScope, taskScope, taskScope,
                "fixture", "fixture",
                [
                    new ManagedCheckout(repo, repo, Git(repo, "rev-parse", "HEAD"), "none", null),
                    new ManagedCheckout(tools, tools, "", "none", null),
                ], []));
            var owner = engine.CreateThread(managed.Id, managed.Name, "Managed task fixture", model);
            SetRow(owner with { Status = ThreadStatus.Running });
            Git(repo, "branch", "managed-next");
            Switch("managed-next");
            Require(Git(repo, "branch", "--show-current") == "fixture" &&
                    workspace.DetailsGitFeedback.Contains("Managed task fixture", StringComparison.Ordinal),
                "a running managed task blocks the checkout of one repository inside its multi-repo folder");

            SetRow(owner with { Status = ThreadStatus.Idle });
            var trackedRoot = dir.CreateSubdirectory("tracked-project").FullName;
            var tracked = new ProjectOption("tracked-fixture", "Tracked folder project", "Local", trackedRoot,
                configuration: new ProjectConfiguration { Folders = [new TrackedProjectFolder(Path.Combine(trackedRoot, "missing"), "missing"), new TrackedProjectFolder(nested, "tracked source")] });
            workspace.Projects.Add(tracked);
            var trackedThread = engine.CreateThread(tracked.Id, tracked.Name, "Tracked source busy", model);
            SetRow(trackedThread with { Status = ThreadStatus.Running });
            Git(repo, "branch", "tracked-next");
            Switch("tracked-next");
            Require(Git(repo, "branch", "--show-current") == "fixture" &&
                    workspace.DetailsGitFeedback.Contains("Tracked source busy", StringComparison.Ordinal),
                "a running local thread protects a checkout shared by its registered tracked folder");

            SetRow(trackedThread with { Status = ThreadStatus.Idle });
            Switch("tracked-next");
            Require(Git(repo, "branch", "--show-current") == "tracked-next",
                "an idle tracked-folder thread does not keep the checkout locked");

            var edit = Path.Combine(repo, "README");
            Git(repo, "checkout", "-b", "conflicting");
            File.WriteAllText(edit, "conflicting branch");
            Git(repo, "commit", "-am", "change readme");
            Git(repo, "checkout", "tracked-next");
            File.WriteAllText(edit, "unsaved local work");

            Switch("conflicting");
            Require(Git(repo, "branch", "--show-current") == "tracked-next" &&
                    File.ReadAllText(edit) == "unsaved local work", "a blocked branch switch preserves HEAD and edits");
            Require(workspace.DetailsGitFeedback is
                    "本地改动会被覆盖，未切换分支。请先提交或储藏改动，再重试。" or
                    "Switching branches would overwrite local changes. Commit or stash them, then try again.",
                "A blocked branch switch shows localized guidance instead of a raw Git error");

            Git(repo, "stash", "push", "--", "README");
            Switch("conflicting");
            Require(Git(repo, "branch", "--show-current") == "conflicting" && workspace.DetailsGitFeedback == "",
                "the switch succeeds and clears the notice after the user puts changes aside");

            void Switch(string branch = "next")
            {
                var operation = workspace.SwitchDetailsBranchCommand.ExecuteAsync(branch);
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
            engine?.Dispose();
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
