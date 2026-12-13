using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // GitVcsDriverCore.test.ts:6766 instantiates only "commit". v1 points at it,
    // but neither a branch nor a tag name is supplied to the worktree manager.
    internal static void NativeWorktreeCommit()
    {
        const string projectId = "worktree-commit", branch = "feature/revision";
        var root = Directory.CreateTempSubdirectory("libercode-worktree-commit-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        Window? window = null;
        try
        {
            var repo = root.CreateSubdirectory("source").FullName;
            var storage = root.CreateSubdirectory("managed").FullName;
            var empty = root.CreateSubdirectory("empty").FullName;
            var machine = new ProjectMachine(command: (directory, executable, args, input, env, token) =>
            {
                Require(executable == "git", "the local commit fixture only invokes Git");
                var isolated = env?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? new Dictionary<string, string>();
                isolated["GIT_CONFIG_NOSYSTEM"] = "1";
                isolated["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                isolated["GIT_CONFIG_COUNT"] = "0";
                isolated["GIT_CONFIG_PARAMETERS"] = "";
                isolated["GIT_ALLOW_PROTOCOL"] = env?.GetValueOrDefault("GIT_ALLOW_PROTOCOL") == "" ? "" : "file";
                isolated["GIT_TERMINAL_PROMPT"] = "0";
                isolated["GIT_NO_LAZY_FETCH"] = "1";
                isolated["GIT_OPTIONAL_LOCKS"] = "0";
                return ProjectMachine.Local.RunAsync(directory, executable, ["-c", "core.hooksPath=" + empty, .. args],
                    token, input, isolated);
            });
            Git(repo, "init", "--template=" + empty, "-qb", "main");
            Git(repo, "config", "user.name", "Fixture");
            Git(repo, "config", "user.email", "fixture@example.invalid");
            Git(repo, "config", "core.autocrlf", "false");
            var file = Path.Combine(repo, "version.txt");
            File.WriteAllText(file, "requested\n");
            Git(repo, "add", "--", "version.txt");
            Git(repo, "commit", "-qm", "requested");
            var commit = Git(repo, "rev-parse", "HEAD");
            Git(repo, "tag", "v1");

            var options = new WorktreeDraftOptions(new ProjectOption(projectId, "Fixture", "local", repo),
                () => null, () => null, _ => null);
            options.WorkspaceMode = options.WorkspaceModes.Single(mode => mode.Value == "worktree");
            var panel = new WorktreeDraftPanel { DataContext = options };
            window = new Window { Content = panel, Width = 460, Height = 620 };
            window.Show();
            panel.GetVisualDescendants().OfType<Expander>().Single().IsExpanded = true;
            Pump(100);
            var manual = panel.FindControl<TextBox>("WorktreeBaseManual")!;
            for (var i = 0; i < 100 && (!manual.IsEffectivelyVisible || manual.Bounds.Height <= 0); i++) Pump(20);
            Require(manual.IsEffectivelyVisible && manual.Focus(), "the native manual base field takes focus");
            window.KeyTextInput(commit);
            Pump(100);
            var requested = (string?)typeof(WorktreeDraftOptions)
                .GetProperty("BaseBranchOverride", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(options);
            Require(manual.Text == commit && options.BaseBranch == commit && options.SelectedBaseReference is null &&
                requested is not null && requested == commit && NewThreadDraftPreferences.IsSafeBaseBranch(requested),
                "typing the full SHA supplies that exact worktree override without picker ownership");

            var db = Path.Combine(root.FullName, "draft.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:" + projectId, repo);
            var preferences = new NewThreadDraftPreferences(repo, null, null, null, true, options.BaseBranch, false);
            var revision = store.WriteNewThreadDraft(projectId, "unsent draft", null, preferences);
            var draft = store.ReadNewThreadDraft(projectId);
            Require(draft is { Body: "unsent draft" } && draft.Revision == revision && draft.Preferences == preferences,
                "the unsent draft stores the entered SHA before creation");

            // Move main after entry. Falling back to HEAD must not pass the assertion.
            File.WriteAllText(file, "advanced\n");
            Git(repo, "commit", "-qam", "advance main");
            var advanced = Git(repo, "rev-parse", "HEAD");
            File.WriteAllText(file, "staged\n");
            Git(repo, "add", "--", "version.txt");
            File.WriteAllText(file, "dirty\n");
            var index = File.ReadAllBytes(Path.Combine(repo, ".git", "index"));
            var config = File.ReadAllBytes(Path.Combine(repo, ".git", "config"));
            Require(advanced != commit && Git(repo, "remote") == "", "main advanced in a repository without remotes");

            // Use the same manager and planning callback as PrepareProjectWorktreeAsync,
            // not a thread submit (which generates a session branch and consumes the draft).
            var manager = new ManagedProjectWorktrees(storage, machine);
            var created = Task.Run(() => manager.CreateAsync(repo, new ProjectConfiguration(), null, branch, requested,
                timeout.Token, record => store.WriteManagedWorktree(projectId, record))).GetAwaiter().GetResult();
            var checkout = created.ProjectPath;
            Require(Git(checkout, "symbolic-ref", "HEAD") == "refs/heads/" + branch &&
                Git(checkout, "rev-parse", "HEAD") == commit &&
                File.ReadAllText(Path.Combine(checkout, "version.txt")) == "requested\n",
                "the real linked feature/revision checkout starts at the requested commit, not the advanced tip");
            foreach (var key in new[] { "t3-merge-base", "t3-merge-base-ref" })
            {
                var lookup = Run(repo, "config", "--local", "--no-includes", "--get-all", $"branch.{branch}.{key}");
                Require(lookup.ExitCode == 1 && lookup.StdOut == "" && lookup.StdErr == "",
                    $"commit-based creation leaves branch.{branch}.{key} absent, not empty or unreadable");
            }
            Require(Git(repo, "symbolic-ref", "HEAD") == "refs/heads/main" && Git(repo, "rev-parse", "HEAD") == advanced &&
                Git(repo, "rev-parse", "refs/tags/v1") == commit && File.ReadAllText(file) == "dirty\n" &&
                File.ReadAllBytes(Path.Combine(repo, ".git", "index")).SequenceEqual(index) &&
                File.ReadAllBytes(Path.Combine(repo, ".git", "config")).SequenceEqual(config) &&
                !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "the source branch, tag, index, dirty content and config stay intact without fetching");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var saved = reopened.ReadManagedWorktree(checkout);
            Require(saved is not null && saved.BaseRef == commit && saved.Branch == branch && saved.Checkouts.Single().BaseCommit == commit &&
                reopened.ReadNewThreadDraft(projectId) == draft && reopened.ListThreads().Count == 0 && manual.Text == commit,
                "only managed checkout metadata records the base; the draft and its revision remain unsent");

            (int ExitCode, string StdOut, string StdErr) Run(string directory, params string[] args) =>
                Task.Run(() => machine.RunAsync(directory, "git", args, timeout.Token)).GetAwaiter().GetResult();

            string Git(string directory, params string[] args)
            {
                var result = Run(directory, args);
                Require(result.ExitCode == 0, result.StdErr);
                return result.StdOut.TrimEnd('\r', '\n');
            }
        }
        finally
        {
            window?.Close();
            root.Delete(recursive: true);
        }
    }
}
