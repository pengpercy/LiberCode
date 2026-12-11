using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkspaceTextCreation()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/git")) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-text-create-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var root = fixture.FullName;
            var seed = Path.Combine(root, "seed");
            var bare = Path.Combine(root, "repo.git");
            var checkout = Path.Combine(bare, "main");
            Git(root, "init", "-qb", "main", seed);
            Git(seed, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", "fixture only");
            Git(root, "clone", "--bare", "-q", seed, bare);
            Git(bare, "worktree", "add", "-q", "--detach", checkout, "HEAD");
            var github = Path.Combine(checkout, ".github");
            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            var inspector = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 800, Height = 630, Content = inspector, DataContext = workspace };
            window.Show();
            foreach (var (directory, relative) in new[]
            {
                (checkout, ".gitignore"), (checkout, ".gitattributes"),
                (checkout, ".github/workflows/ci.yml"), (checkout, "vendor/lib.git/README.md"),
                (github, "CODEOWNERS"), (checkout, "plan.md"),
            })
            {
                Require(AddLocalProjectFixture(workspace, directory) is null, "the ordinary disposable workspace is selected");
                workspace.SelectInspectorTabCommand.Execute("Files");
                workspace.ShowFileTreeCommand.Execute(null);
                Pump(100);
                var path = Path.Combine(directory, relative);
                Require(!File.Exists(path), "the frozen fixture file does not already exist");
                OpenAndType(relative, "ok\n");
                Await(() => File.Exists(path) && workspace.ActiveInspectorFile?.FullPath == path && workspace.IsFileViewerVisible,
                    "native creation publishes a new workspace file and opens it in the same inspector");
                Require(File.ReadAllBytes(path).AsSpan().SequenceEqual("ok\n"u8), "native creation preserves the fixture's exact UTF-8 bytes");
            }
            var prior = Path.Combine(checkout, "plan.md");
            workspace.ShowFileTreeCommand.Execute(null);
            Pump(100);
            OpenAndType("plan.md", "must not overwrite\n");
            var feedback = inspector.FindControl<TextBlock>("WorkspaceTextCreationFeedback")!;
            Await(() => !string.IsNullOrWhiteSpace(feedback.Text), "an existing file gives visible creation feedback");
            Require(File.ReadAllBytes(prior).AsSpan().SequenceEqual("ok\n"u8), "native creation never overwrites an existing file");
            Click(window!, inspector.FindControl<Button>("WorkspaceTextCreationCancel")!);

            void OpenAndType(string path, string contents)
            {
                var open = inspector.FindControl<Button>("OpenWorkspaceTextCreationButton");
                Require(open is { IsEffectivelyVisible: true, IsEnabled: true },
                    "the real Files tree can explicitly create a new local text file");
                Click(window!, open!);
                inspector.FindControl<TextBox>("WorkspaceTextCreationPath")!.Text = path;
                inspector.FindControl<TextBox>("WorkspaceTextCreationContents")!.Text = contents;
                Pump(50);
                Click(window!, inspector.FindControl<Button>("WorkspaceTextCreationSave")!);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }

        static void Git(string directory, params string[] args)
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var local = new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_NOSYSTEM"] = "1" };
            var task = ProjectMachine.Local.RunAsync(directory, "/usr/bin/git",
                ["-c", "core.hooksPath=/dev/null", .. args], budget.Token, environment: local);
            Await(() => task.IsCompleted, "the disposable local Git fixture operation completes");
            Require(task.GetAwaiter().GetResult().ExitCode == 0, "the disposable repository and linked checkout are created locally");
        }

        static void Await(Func<bool> ready, string reason)
        {
            var elapsed = Stopwatch.StartNew();
            while (!ready() && elapsed.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(ready(), reason);
        }
    }
}
