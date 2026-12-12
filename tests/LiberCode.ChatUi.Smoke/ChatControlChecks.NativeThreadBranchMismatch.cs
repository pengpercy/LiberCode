using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeThreadBranchMismatch()
    {
        var temporary = Directory.CreateTempSubdirectory("libercode-native-thread-branch-");
        var directory = temporary.CreateSubdirectory("checkout").FullName;
        const string threadBranch = "feature/thread";
        const string currentBranch = "feature/current";
        const string project = "ordinary-thread-branch-fixture";
        MainWindowViewModel? workspace = null;
        SqliteOrchestrationEngine? store = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", threadBranch);
            var file = Path.Combine(directory, "draft.txt");
            File.WriteAllText(file, "initial\n");
            Git("add", "--", "draft.txt");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", "Initial");
            var database = Path.Combine(temporary.FullName, "workspace.sqlite");
            string expectedId, unknownId, currentId;
            using (var seed = new SqliteOrchestrationEngine(database))
            {
                seed.WriteSetting("project.location:" + project, directory);
                expectedId = seed.CreateThread(project, "Local project", "A conversation on its original branch", Selection).ThreadId;
                unknownId = seed.CreateThread(project, "Local project", "Conversation with no known branch", Selection).ThreadId;
                currentId = seed.CreateThread(project, "Local project", "Conversation on the current branch", Selection).ThreadId;
                seed.WriteThreadUiStates([
                    new(expectedId, new ThreadUiState(false, false, false, null, true, null, Git("symbolic-ref", "--short", "HEAD"), null)),
                    new(unknownId, new ThreadUiState(false, false, false, null, true, null, null, null)),
                    new(currentId, new ThreadUiState(false, false, false, null, true, null, currentBranch, null))
                ]);
            }
            Git("switch", "-qc", currentBranch);
            File.WriteAllText(file, "uncommitted local change\n");
            var index = File.ReadAllBytes(Path.Combine(directory, ".git", "index"));
            var content = File.ReadAllBytes(file);
            var oid = Git("rev-parse", "HEAD");

            var reopened = store = new SqliteOrchestrationEngine(database);
            var model = workspace = new MainWindowViewModel(reopened);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(model.Settings, null);
            var details = new ThreadDetails { DataContext = model };
            window = new Window { Width = 520, Height = 720, Content = details };
            Select(expectedId);
            window.Show();
            Wait(() => model.IsDetailsGitAvailable && model.DetailsBranchName == currentBranch,
                "the native details read the real local checkout");
            var label = details.FindControl<TextBlock>("ThreadDetailsLocalBranchMismatch");
            Wait(() => label is { IsEffectivelyVisible: true, Text: { } text } &&
                    text.Contains(threadBranch, StringComparison.Ordinal) && text.Contains(currentBranch, StringComparison.Ordinal),
                "ordinary local details distinguish the persisted conversation branch from the actual checked-out branch");
            Select(unknownId);
            Wait(() => label is { IsEffectivelyVisible: false }, "the warning clears for a conversation with unknown branch");
            Select(currentId);
            Wait(() => label is { IsEffectivelyVisible: false }, "the current checkout has no warning for a matching conversation");
            Select(expectedId);
            Wait(() => label is { IsEffectivelyVisible: true }, "returning to the original conversation restores its own warning");

            var associated = model.ActiveThread!;
            model.ActiveThread = associated with { LocalSideChatParentId = "fixture-side-owner" };
            Wait(() => label is { IsEffectivelyVisible: false }, "side conversations do not inherit an ordinary checkout warning");
            model.ActiveThread = associated with { IsBorrowedWorktree = true };
            Wait(() => label is { IsEffectivelyVisible: false }, "borrowed worktrees do not use an ordinary checkout warning");
            model.ActiveThread = associated;
            Wait(() => label is { IsEffectivelyVisible: true }, "ordinary checkout warning returns without switching Git");

            Require(Git("symbolic-ref", "--short", "HEAD") == currentBranch && Git("rev-parse", "HEAD") == oid &&
                File.ReadAllBytes(file).SequenceEqual(content) &&
                File.ReadAllBytes(Path.Combine(directory, ".git", "index")).SequenceEqual(index),
                "viewing the warning never changes the checkout, dirty file or index");
            Git("switch", "--detach", "-q");
            model.RefreshThreadDetails();
            Wait(() => model.DetailsBranchName == "HEAD" && label is { IsEffectivelyVisible: false },
                "a detached checkout does not announce a named branch mismatch");
            Require(reopened.ReadThreadUiStates()[expectedId].Branch == threadBranch &&
                reopened.ReadThreadUiStates()[unknownId].Branch is null &&
                reopened.ReadThreadUiStates()[currentId].Branch == currentBranch,
                "observing other branches does not rewrite persisted ordinary conversation branches");

            void Select(string id) => model.ActiveThread = model.Threads.Single(row => row.ThreadId == id);
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(workspace, null);
            store?.Dispose();
            temporary.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var process = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "git", args, timeout.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0"
                }));
            var result = process.GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local Git fixture: " + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> condition, string message)
        {
            for (var iteration = 0; iteration < 250 && !condition(); iteration++) Pump(20);
            Require(condition(), message);
        }
    }
}
